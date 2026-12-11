// Copyright (c) 2023 bradson
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
//
// Portable Performance adaptation for RimWorld 1.7 (BP-25/BP-36,
// documentacion/04_plan/PLAN_MAESTRO.md section 1.3 A*16 + section 2.2 BP-36). Concept and
// target selection come from Performance-Fish HediffSetCaching (index idea
// also noted for RimTurbo/Kingfisher in the plan); the reimplementation
// below is written from the verified vanilla 1.7 IL (no Performance-Fish
// source line is copied), and the stamp validation and skip diagnostics
// are original.
//
// Evidencia verificada (1.7.5028, tmp\api-verified-game-dump-l3c.txt +
// tmp\IlBodyScanTool, Assembly-CSharp.dll):
//   HediffSet.GetFirstHediffOfDef(HediffDef, bool): escaneo lineal de
//     hediffs; devuelve el primero con def == pedida y, si
//     mustBeVisible, Visible == true (Hediff.get_Visible: campo visible
//     o CurStage.becomeVisible).
//   HediffSet.HasHediff(HediffDef, bool): misma logica, devuelve bool.
//   HediffSet.GetNotMissingParts(...): iterador sobre
//     pawn.def.race.body.AllParts filtrando !PartIsMissing(parte) y
//     height/depth/tag/partParent; PartIsMissing escanea hediffs por
//     Hediff_MissingPart con Part == parte. NO se cubre (BP-25 ni BP-36):
//     la semantica perezosa del iterador (evaluacion durante la
//     enumeracion) hace que materializar la lista en un prefijo no sea
//     un reemplazo trivialmente exacto; queda SKIP-DOCUMENTADO en BP-36.
//
// BP-36 (L6, evidencia 1.7.5028, tmp\api-verified-game-dump-l6.txt +
// tmp\IlBodyScanTool, Assembly-CSharp.dll; cuerpos completos):
//   PartIsMissing(BodyPartRecord) y HasMissingPartFor(BodyPartRecord)
//     tienen cuerpo identico: escanean hediffs; true si algun hediff con
//     Part == parte (comparacion por referencia, bne.un) es
//     Hediff_MissingPart. GetMissingPartFor(part) devuelve el primero
//     asi, o null. La lista MissingParts del indice (Hediff_MissingPart
//     en orden de lista, validada por Stamps.Version(hediffs)) con Part
//     leido EN VIVO reproduce exactamente eso.
//   GetHediffCount(def): cuenta hediff.def == def (bne.un); el indice da
//     ByDef[def].Count y NullDefCount para def == null.
//   GetMostRecentHediff(def): minimo ageTicks estricto (< para
//     reemplazar; el primero gana empates); se replica sobre los
//     candidatos ByDef[def] en orden de lista, ageTicks en vivo.
//   HasHediff(def, part, mustBeVisible): candidatos ByDef[def] con Part
//     y Visible en vivo, igual que BP-25 con la condicion de parte.
//   SKIP-DOCUMENTADO (identidad/laziness observable, no materializable
//     sin romper paridad):
//   - GetNotMissingParts: devuelve un iterador nuevo <...d__88> por
//     llamada; MoveNext lee pawn.def.race.body.AllParts y llama
//     PartIsMissing DURANTE la enumeracion (mutaciones entre la llamada
//     y la enumeracion, o a mitad de enumeracion, son observables).
//     Una lista materializada cambia tipo/identidad y anticipa la
//     evaluacion. Queda vanilla; su coste interno baja via PartIsMissing.
//   - GetInjuredParts / GetNaturallyHealingInjuredParts: devuelven las
//     listas ESTATICAS tmpInjuredParts/tmpNaturallyHealingInjuredParts
//     (Clear+rebuild por llamada, identidad compartida entre pawns);
//     servir una lista propia cambia la identidad observable y la
//     semantica de sobreescritura. Quedan vanilla.
//   - GetMissingPartsCommonAncestors: vanilla ya cachea en el campo
//     cachedMissingPartsCommonAncestors (getter de 21 B); nada que memoizar.
//   - TryGetHediff(def, out): prefijo con parametro out de Harmony +
//     equivalente exacto ya cubierto por BP-25 (GetFirstHediffOfDef);
//     no se parchea (riesgo de firma sin ganancia nueva).
//
// Exactitud: el indice guarda, por HediffDef, la lista ORDENADA de
// hediffs de ese def tomada de la lista hediffs vigente (validada por
// referencia + _version via Stamps). La visibilidad se evalua EN VIVO
// sobre los candidatos en cada consulta (Visible puede cambiar sin que
// la lista mute: campo visible / etapa por severidad), asi que ni el
// primer visible ni el conteo visible pueden quedar stale. Con la
// lista sin cambios, def ausente en el indice <=> vanilla devuelve
// null/false, y presente <=> el mismo primer candidato que vanilla.
//
// Conflictos: auto-off si otro mod (YaOpt/RimTurbo u otro) ya parchea
// cualquiera de los dos metodos (Compat.HasForeignOwners), nunca se
// reclama un metodo ajeno.

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Verse;

namespace PortablePerformance;

/// <summary>
/// A*16 (plan section 1.3, BP-25): serves
/// <c>HediffSet.GetFirstHediffOfDef</c> and
/// <c>HediffSet.HasHediff(HediffDef, bool)</c> from a per-HediffSet index
/// by HediffDef, rebuilt only when the hediffs list reference or its
/// version changes (via <see cref="Stamps"/>). Candidates keep list
/// order and <c>Visible</c> is evaluated live per query, so visibility
/// flips without list mutation cannot serve stale results. Entries for
/// a pawn are purged through FishCacheGc on despawn/destroy; the index
/// itself dies with the HediffSet.
/// </summary>
internal sealed class FishHediffSetOptimization : IAdvancedOptimization
{
    public OptimizationDef GetDef() => Def;

    internal static readonly OptimizationDef Def = new OptimizationDef
    {
        Key = "fishhediffset",
        Label = "HediffSet.GetFirstHediffOfDef/HasHediff index by def  (exact)",
        Description = "Looking up the first hediff of a given kind, or whether a pawn has one, used to scan the " +
                      "whole hediff list on every call. Now a per-pawn index by hediff def (list order preserved, " +
                      "visibility checked live) answers in O(1) for the common case and rebuilds only when the " +
                      "hediff list itself changes. Exact; BP-36 extends the same index to missing-part and " +
                      "count/recent queries and documents GetNotMissingParts as SKIP (lazy iterator identity). " +
                      "Auto-off if another mod (YaOpt/RimTurbo) already patches these methods.",
        DefaultOn = true,
        Install = Install,
        Reset = Reset,
    };

    private const string Owner = "FishHediffSetCache";

    // Shared with BP-36 (FishHediffSetListsOptimization, same file): one
    // index per HediffSet, rebuilt only on hediff-list stamp changes.
    internal sealed class State
    {
        internal List<Hediff> Source;
        internal int Version = -1;
        internal readonly Dictionary<HediffDef, List<Hediff>> ByDef = new();

        // BP-36 derived data, rebuilt with the same stamp: every
        // Hediff_MissingPart in list order (any def), the count of
        // def==null entries (GetHediffCount(null)), and the poison flag
        // for null entries (vanilla throws NullReferenceException on
        // those; serving from the index would silently diverge, so
        // poisoned sets always fall back to vanilla).
        internal readonly List<Hediff_MissingPart> MissingParts = new();
        internal int NullDefCount;
        internal bool Poisoned;
    }

    internal sealed class HediffIndexPurger : IPurgeable
    {
        public void Purge(Thing thing)
        {
            if (thing is Pawn pawn && pawn.health != null && pawn.health.hediffSet != null)
                caches.Remove(pawn.health.hediffSet);
        }
    }

    internal static readonly ConditionalWeakTable<HediffSet, State> caches = new();
    internal static readonly HediffIndexPurger purger = new();
    private static int telemetrySlot = -1;
    private static bool installed;

    private static void Install(Harmony harmony)
    {
        if (installed)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Installed; HediffSet index by HediffDef (already installed).");
            return;
        }

        var getFirst = StrictMethod(
            nameof(HediffSet.GetFirstHediffOfDef), typeof(Hediff), typeof(HediffDef), typeof(bool));
        var hasHediff = StrictMethod(
            nameof(HediffSet.HasHediff), typeof(bool), typeof(HediffDef), typeof(bool));
        if (getFirst == null || hasHediff == null)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: HediffSet.GetFirstHediffOfDef(HediffDef,bool) or HasHediff(HediffDef,bool) did not match " +
                "the exact 1.7 signature (SKIP-DOCUMENTADO, BP-25).");
            Log.Warning("[Portable Performance] a HediffSet query did not resolve to the exact 1.7 signature; " +
                "hediff queries stay vanilla (SKIP-DOCUMENTADO, BP-25).");
            return;
        }

        if (Stamps.IsUnsafe<Hediff>())
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: the List<Hediff> stamp did not change on mutation in the Stamps probe; vanilla " +
                "fallback (SKIP-DOCUMENTADO, BP-25).");
            Log.Warning("[Portable Performance] List<Hediff> stamp unsafe in the Stamps probe; HediffSet " +
                "queries stay vanilla (SKIP-DOCUMENTADO, BP-25).");
            return;
        }

        foreach (var method in new MethodBase[] { getFirst, hasHediff })
        {
            if (Compat.HasForeignOwners(method, out var owners))
            {
                Diagnostics.SetAdvancedStatus(Def.Key,
                    $"Off: {method.DeclaringType?.Name}.{method.Name} is patched by another mod ({owners}); " +
                    "auto-off, HediffSet queries stay vanilla (BP-25).");
                return;
            }
        }

        foreach (var method in new MethodBase[] { getFirst, hasHediff })
        {
            if (!PatchRegistry.TryClaim(method, Owner, PatchCategory.Cache))
            {
                Diagnostics.SetAdvancedStatus(Def.Key,
                    $"Off: {method.DeclaringType?.Name}.{method.Name} is owned by another Portable Performance patch (BP-25).");
                return;
            }
        }

        telemetrySlot = Telemetry.Register("fish.hediffset");
        FishCacheGc.Register(purger);
        harmony.Patch(getFirst,
            prefix: new HarmonyMethod(typeof(FishHediffSetOptimization), nameof(GetFirstHediffOfDefPrefix)));
        harmony.Patch(hasHediff,
            prefix: new HarmonyMethod(typeof(FishHediffSetOptimization), nameof(HasHediffPrefix)));
        installed = true;
        Diagnostics.SetAdvancedStatus(Def.Key,
            "Installed; per-HediffSet index by HediffDef, rebuilt on hediff-list changes, visibility live. " +
            "GetNotMissingParts stays vanilla (SKIP-DOCUMENTADO lazy iterator, BP-36).");
    }

    private static void Reset()
    {
        // Index entries self-invalidate against the hediffs list stamp;
        // only the install latch resets so the next InstallAll
        // re-patches after UnpatchAll.
        installed = false;
    }

    internal static State EnsureIndex(HediffSet set, List<Hediff> hediffs)
    {
        var state = caches.GetValue(set, static _ => new State());
        var version = Stamps.Version(hediffs);
        if (ReferenceEquals(state.Source, hediffs) && state.Version == version)
            return state;

        state.ByDef.Clear();
        state.MissingParts.Clear();
        state.NullDefCount = 0;
        state.Poisoned = false;
        for (var i = 0; i < hediffs.Count; i++)
        {
            var hediff = hediffs[i];
            if (hediff == null)
            {
                // Vanilla dereferences every entry (def/Part) and throws
                // here; mark poisoned so prefixes fall back to vanilla.
                state.Poisoned = true;
                continue;
            }

            if (hediff is Hediff_MissingPart missing)
                state.MissingParts.Add(missing);

            if (hediff.def == null)
            {
                state.NullDefCount++;
                continue;
            }

            if (!state.ByDef.TryGetValue(hediff.def, out var candidates))
            {
                candidates = new List<Hediff>();
                state.ByDef.Add(hediff.def, candidates);
            }

            candidates.Add(hediff);
        }

        state.Source = hediffs;
        state.Version = Stamps.Version(hediffs);
        return state;
    }

    private static bool CanServe(HediffSet set, HediffDef def, out List<Hediff> hediffs)
    {
        hediffs = null;
        if (!installed || set == null || def == null || !UnityData.IsInMainThread)
            return false;

        hediffs = set.hediffs;
        return hediffs != null;
    }

    public static bool GetFirstHediffOfDefPrefix(
        HediffSet __instance, HediffDef __0, bool __1, ref Hediff __result)
    {
        if (!CanServe(__instance, __0, out var hediffs))
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        var state = EnsureIndex(__instance, hediffs);
        if (state.Poisoned)
        {
            // Vanilla throws on the null entry; never serve over it.
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        Telemetry.Hit(telemetrySlot);
        if (!state.ByDef.TryGetValue(__0, out var candidates))
        {
            __result = null;
            return false;
        }

        if (!__1)
        {
            __result = candidates[0];
            return false;
        }

        // Visibility is live state (field/CurStage), never cached: scan
        // only this def's candidates, in vanilla list order.
        for (var i = 0; i < candidates.Count; i++)
        {
            if (candidates[i].Visible)
            {
                __result = candidates[i];
                return false;
            }
        }

        __result = null;
        return false;
    }

    public static bool HasHediffPrefix(
        HediffSet __instance, HediffDef __0, bool __1, ref bool __result)
    {
        if (!CanServe(__instance, __0, out var hediffs))
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        var state = EnsureIndex(__instance, hediffs);
        if (state.Poisoned)
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        Telemetry.Hit(telemetrySlot);
        if (!state.ByDef.TryGetValue(__0, out var candidates))
        {
            __result = false;
            return false;
        }

        if (!__1)
        {
            __result = true;
            return false;
        }

        for (var i = 0; i < candidates.Count; i++)
        {
            if (candidates[i].Visible)
            {
                __result = true;
                return false;
            }
        }

        __result = false;
        return false;
    }

    // Exact identity only: HasHediff/GetFirstHediffOfDef declared on
    // HediffSet itself, instance, exact return and parameter types.
    // (The generic HasHediff<T> stays vanilla; the (def, part, bool)
    // overload is claimed by BP-36 below, same file/index.)
    private static MethodInfo StrictMethod(
        string name, Type returnType, params Type[] parameterTypes)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Instance | BindingFlags.Static;
        foreach (var method in typeof(HediffSet).GetMethods(flags))
        {
            if (method.Name != name
                || method.DeclaringType != typeof(HediffSet)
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
}

/// <summary>
/// BP-36 (plan section 2.2): completes HediffSetCaching over the SAME
/// stamp-validated index as BP-25 (one index per HediffSet, rebuilt only
/// when the hediffs list reference or its <c>_version</c> changes via
/// <see cref="Stamps"/>). Serves <c>PartIsMissing</c>,
/// <c>HasMissingPartFor</c> and <c>GetMissingPartFor</c> from the cached
/// <c>Hediff_MissingPart</c> list with <c>Part</c> read live per query;
/// <c>GetHediffCount</c> and <c>GetMostRecentHediff</c> from the by-def
/// candidates (ageTicks live, vanilla strict-less-than tie-break); and
/// the <c>HasHediff(def, part, mustBeVisible)</c> overload with part and
/// visibility live. Null hediff entries poison the set back to vanilla
/// (vanilla throws on them). GetNotMissingParts, GetInjuredParts,
/// GetNaturallyHealingInjuredParts and GetMissingPartsCommonAncestors
/// stay vanilla: SKIP-DOCUMENTADO in the file header (lazy-iterator /
/// static-tmp-list identity, vanilla-side caching). Auto-off if another
/// mod patches any claimed method.
/// </summary>
internal sealed class FishHediffSetListsOptimization : IAdvancedOptimization
{
    public OptimizationDef GetDef() => Def;

    internal static readonly OptimizationDef Def = new OptimizationDef
    {
        Key = "fishhediffsetlists",
        Label = "HediffSet missing-part/count/recent queries from the BP-25 index  (exact)",
        Description = "Completes HediffSetCaching on the same stamp-validated per-pawn index as the first/Has " +
                      "queries: PartIsMissing, HasMissingPartFor, GetMissingPartFor, GetHediffCount, " +
                      "GetMostRecentHediff and HasHediff(def, part, visible) answer from the cached candidates " +
                      "with Part/Visible/ageTicks read live, rebuilding only when the hediff list itself changes. " +
                      "Exact. GetNotMissingParts stays vanilla (SKIP-DOCUMENTADO: lazy iterator identity and " +
                      "deferred evaluation), as do the static-tmp-list injured-part getters. Auto-off if another " +
                      "mod (YaOpt/RimTurbo) already patches these methods.",
        DefaultOn = true,
        Install = Install,
        Reset = Reset,
    };

    private const string Owner = "FishHediffSetLists";

    private static int telemetrySlot = -1;
    private static bool installed;

    private static void Install(Harmony harmony)
    {
        if (installed)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Installed; HediffSet missing-part/count/recent queries over the shared index (already installed).");
            return;
        }

        // String literals on purpose: HasHediff is overloaded; the strict
        // resolver must tell (def, bool), (def, part, bool) and the
        // generic form apart by exact parameter types.
        var partIsMissing = StrictMethod(
            "PartIsMissing", typeof(bool), typeof(BodyPartRecord));
        var hasMissingPartFor = StrictMethod(
            "HasMissingPartFor", typeof(bool), typeof(BodyPartRecord));
        var getMissingPartFor = StrictMethod(
            "GetMissingPartFor", typeof(Hediff), typeof(BodyPartRecord));
        var getHediffCount = StrictMethod(
            "GetHediffCount", typeof(int), typeof(HediffDef));
        var getMostRecentHediff = StrictMethod(
            "GetMostRecentHediff", typeof(Hediff), typeof(HediffDef));
        var hasHediffPart = StrictMethod(
            "HasHediff", typeof(bool), typeof(HediffDef), typeof(BodyPartRecord), typeof(bool));

        if (partIsMissing == null || hasMissingPartFor == null || getMissingPartFor == null
            || getHediffCount == null || getMostRecentHediff == null || hasHediffPart == null)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: a BP-36 HediffSet list query did not match the exact 1.7 signature " +
                "(PartIsMissing/HasMissingPartFor/GetMissingPartFor/GetHediffCount/GetMostRecentHediff/" +
                "HasHediff(def,part,bool)); vanilla untouched (SKIP-DOCUMENTADO, BP-36).");
            Log.Warning("[Portable Performance] a BP-36 HediffSet list query did not resolve to the exact 1.7 " +
                "signature; those queries stay vanilla (SKIP-DOCUMENTADO, BP-36).");
            return;
        }

        if (Stamps.IsUnsafe<Hediff>())
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: the List<Hediff> stamp did not change on mutation in the Stamps probe; vanilla " +
                "fallback (SKIP-DOCUMENTADO, BP-36).");
            Log.Warning("[Portable Performance] List<Hediff> stamp unsafe in the Stamps probe; BP-36 HediffSet " +
                "list queries stay vanilla (SKIP-DOCUMENTADO, BP-36).");
            return;
        }

        var targets = new MethodBase[]
        {
            partIsMissing, hasMissingPartFor, getMissingPartFor,
            getHediffCount, getMostRecentHediff, hasHediffPart,
        };
        foreach (var method in targets)
        {
            if (Compat.HasForeignOwners(method, out var owners))
            {
                Diagnostics.SetAdvancedStatus(Def.Key,
                    $"Off: {method.DeclaringType?.Name}.{method.Name} is patched by another mod ({owners}); " +
                    "auto-off, BP-36 HediffSet list queries stay vanilla (BP-36).");
                return;
            }
        }

        foreach (var method in targets)
        {
            if (!PatchRegistry.TryClaim(method, Owner, PatchCategory.Cache))
            {
                Diagnostics.SetAdvancedStatus(Def.Key,
                    $"Off: {method.DeclaringType?.Name}.{method.Name} is owned by another Portable Performance patch (BP-36).");
                return;
            }
        }

        telemetrySlot = Telemetry.Register("fish.hediffset.lists");
        // Same shared index/purger as BP-25; Register dedups by reference.
        FishCacheGc.Register(FishHediffSetOptimization.purger);
        harmony.Patch(partIsMissing,
            prefix: new HarmonyMethod(typeof(FishHediffSetListsOptimization), nameof(PartIsMissingPrefix)));
        harmony.Patch(hasMissingPartFor,
            prefix: new HarmonyMethod(typeof(FishHediffSetListsOptimization), nameof(HasMissingPartForPrefix)));
        harmony.Patch(getMissingPartFor,
            prefix: new HarmonyMethod(typeof(FishHediffSetListsOptimization), nameof(GetMissingPartForPrefix)));
        harmony.Patch(getHediffCount,
            prefix: new HarmonyMethod(typeof(FishHediffSetListsOptimization), nameof(GetHediffCountPrefix)));
        harmony.Patch(getMostRecentHediff,
            prefix: new HarmonyMethod(typeof(FishHediffSetListsOptimization), nameof(GetMostRecentHediffPrefix)));
        harmony.Patch(hasHediffPart,
            prefix: new HarmonyMethod(typeof(FishHediffSetListsOptimization), nameof(HasHediffPartPrefix)));
        installed = true;
        Diagnostics.SetAdvancedStatus(Def.Key,
            "Installed; missing-part/count/recent HediffSet queries served from the shared BP-25 index, " +
            "rebuilt on hediff-list changes, Part/Visible/ageTicks live. GetNotMissingParts stays vanilla " +
            "(SKIP-DOCUMENTADO lazy iterator, BP-36).");
    }

    private static void Reset()
    {
        // Index entries self-invalidate against the hediffs list stamp;
        // only the install latch resets so the next InstallAll
        // re-patches after UnpatchAll.
        installed = false;
    }

    private static bool CanServe(HediffSet set, out List<Hediff> hediffs)
    {
        hediffs = null;
        if (!installed || set == null || !UnityData.IsInMainThread)
            return false;

        hediffs = set.hediffs;
        return hediffs != null;
    }

    // Vanilla PartIsMissing/HasMissingPartFor: exists Hediff_MissingPart
    // with Part == part (reference equality, IL bne.un). Part is a live
    // field read per candidate, list order preserved.
    private static bool MissingExists(FishHediffSetOptimization.State state, BodyPartRecord part)
    {
        var missing = state.MissingParts;
        for (var i = 0; i < missing.Count; i++)
        {
            if (ReferenceEquals(missing[i].Part, part))
                return true;
        }

        return false;
    }

    public static bool PartIsMissingPrefix(
        HediffSet __instance, BodyPartRecord __0, ref bool __result)
    {
        if (!CanServe(__instance, out var hediffs))
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        var state = FishHediffSetOptimization.EnsureIndex(__instance, hediffs);
        if (state.Poisoned)
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        Telemetry.Hit(telemetrySlot);
        __result = MissingExists(state, __0);
        return false;
    }

    public static bool HasMissingPartForPrefix(
        HediffSet __instance, BodyPartRecord __0, ref bool __result)
    {
        if (!CanServe(__instance, out var hediffs))
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        var state = FishHediffSetOptimization.EnsureIndex(__instance, hediffs);
        if (state.Poisoned)
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        Telemetry.Hit(telemetrySlot);
        __result = MissingExists(state, __0);
        return false;
    }

    public static bool GetMissingPartForPrefix(
        HediffSet __instance, BodyPartRecord __0, ref Hediff __result)
    {
        if (!CanServe(__instance, out var hediffs))
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        var state = FishHediffSetOptimization.EnsureIndex(__instance, hediffs);
        if (state.Poisoned)
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        Telemetry.Hit(telemetrySlot);
        var missing = state.MissingParts;
        for (var i = 0; i < missing.Count; i++)
        {
            if (ReferenceEquals(missing[i].Part, __0))
            {
                __result = missing[i];
                return false;
            }
        }

        __result = null;
        return false;
    }

    public static bool GetHediffCountPrefix(
        HediffSet __instance, HediffDef __0, ref int __result)
    {
        if (!CanServe(__instance, out var hediffs))
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        var state = FishHediffSetOptimization.EnsureIndex(__instance, hediffs);
        if (state.Poisoned)
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        Telemetry.Hit(telemetrySlot);
        if (__0 == null)
        {
            __result = state.NullDefCount;
            return false;
        }

        __result = state.ByDef.TryGetValue(__0, out var candidates) ? candidates.Count : 0;
        return false;
    }

    public static bool GetMostRecentHediffPrefix(
        HediffSet __instance, HediffDef __0, ref Hediff __result)
    {
        // def == null matches null-def entries, which the by-def index
        // does not group; fall back to vanilla for that case only.
        if (__0 == null || !CanServe(__instance, out var hediffs))
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        var state = FishHediffSetOptimization.EnsureIndex(__instance, hediffs);
        if (state.Poisoned)
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        Telemetry.Hit(telemetrySlot);
        if (!state.ByDef.TryGetValue(__0, out var candidates))
        {
            __result = null;
            return false;
        }

        // Vanilla: replace only on strictly smaller ageTicks (first wins
        // ties); ageTicks is live state, never cached.
        Hediff best = null;
        for (var i = 0; i < candidates.Count; i++)
        {
            var candidate = candidates[i];
            if (best == null || candidate.ageTicks < best.ageTicks)
                best = candidate;
        }

        __result = best;
        return false;
    }

    public static bool HasHediffPartPrefix(
        HediffSet __instance, HediffDef __0, BodyPartRecord __1, bool __2, ref bool __result)
    {
        if (__0 == null || !CanServe(__instance, out var hediffs))
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        var state = FishHediffSetOptimization.EnsureIndex(__instance, hediffs);
        if (state.Poisoned)
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        Telemetry.Hit(telemetrySlot);
        if (!state.ByDef.TryGetValue(__0, out var candidates))
        {
            __result = false;
            return false;
        }

        for (var i = 0; i < candidates.Count; i++)
        {
            var candidate = candidates[i];
            if (!ReferenceEquals(candidate.Part, __1))
                continue;

            if (!__2 || candidate.Visible)
            {
                __result = true;
                return false;
            }
        }

        __result = false;
        return false;
    }

    // Exact identity only: instance methods declared on HediffSet itself,
    // exact return and parameter types (same pattern as BP-25).
    private static MethodInfo StrictMethod(
        string name, Type returnType, params Type[] parameterTypes)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Instance | BindingFlags.Static;
        foreach (var method in typeof(HediffSet).GetMethods(flags))
        {
            if (method.Name != name
                || method.DeclaringType != typeof(HediffSet)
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
}
