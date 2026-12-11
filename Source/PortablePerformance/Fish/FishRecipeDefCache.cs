// Copyright (c) 2023 bradson
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
//
// Portable Performance adaptation for RimWorld 1.7 (BP-16,
// documentacion/04_plan/PLAN_MAESTRO.md section 1.3 A*07). Concept and target selection
// come from Performance-Fish RecipeDefCaching; the reimplementation below
// is written from the verified vanilla 1.7 IL (no Performance-Fish source
// line is copied), and the stamp validation, foreign-owner auto-off and
// skip diagnostics are original code.
//
// Evidencia verificada (1.7.5028): RecipeDef.get_AllRecipeUsers es un
// iterador: rinde recipeUsers (campo List<ThingDef>) y recorre
// DefDatabase<ThingDef>.AllDefsListForReading llamando recipes.Contains(this)
// en cada def. Una enumeracion cuesta el escaneo lineal completo; el
// resultado solo cambia si cambia la lista de defs o la propia recipeUsers,
// que son exactamente los dos stamps validados abajo (via Stamps, BP-07).
// YaOpt parchea el mismo getter (documentacion/03_arquitectura/PROPIEDAD.md): si hay un dueno
// ajeno, esta feature se auto-apaga y vanilla ajeno corre intacto.

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using Verse;

namespace PortablePerformance;

/// <summary>
/// A*07 (plan section 1.3, BP-16): materializes
/// <c>RecipeDef.AllRecipeUsers</c> per recipe in a ConditionalWeakTable.
/// The prefix serves the cached list (a fresh copy, so a caller mutating
/// its result cannot corrupt the entry) when both stamps still match:
/// the <see cref="Stamps"/> version of
/// <c>DefDatabase&lt;ThingDef&gt;.AllDefsListForReading</c> and of the
/// recipe's own <c>recipeUsers</c> list. On a miss the vanilla iterator
/// runs and the postfix materializes it (enumerating it once, now),
/// revalidates both stamps and stores the result; the caller receives a
/// copy as well. A Building flag guards re-entry while materializing.
///
/// Auto-off: if any foreign Harmony owner patches the getter (YaOpt owns
/// this target per PROPIEDAD.md), Install records the skip and patches
/// nothing. If the List&lt;ThingDef&gt; stamp probe is unsafe on this
/// runtime, vanilla runs untouched as well.
/// </summary>
internal sealed class RecipeDefAllRecipeUsersOptimization : IAdvancedOptimization
{
    public OptimizationDef GetDef() => Def;

    internal static readonly OptimizationDef Def = new OptimizationDef
    {
        Key = "recipeusers",
        Label = "RecipeDef.AllRecipeUsers cache  (exact)",
        Description = "Caches RecipeDef.AllRecipeUsers per recipe. Vanilla is a lazy iterator that scans every " +
                      "ThingDef on each enumeration; the cached list is revalidated against the versions of " +
                      "DefDatabase<ThingDef>.AllDefsListForReading and of the recipe's own recipeUsers list. " +
                      "Auto-off when another mod (e.g. YaOpt) already patches the getter.",
        DefaultOn = true,
        Install = Install,
        Reset = Reset,
    };

    private const string Owner = "FishRecipeDefCache";

    private sealed class Entry
    {
        internal List<ThingDef> Result;
        internal List<ThingDef> DefsSource;
        internal int DefsVersion;
        internal List<ThingDef> UsersSource;
        internal int UsersVersion;
        internal bool Valid;
        internal bool Building;
    }

    private static readonly ConditionalWeakTable<RecipeDef, Entry> caches = new();
    private static AccessTools.FieldRef<RecipeDef, List<ThingDef>> recipeUsersField;
    private static int telemetrySlot = -1;
    private static bool installed;

    private static void Install(Harmony harmony)
    {
        if (installed)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Installed; per-recipe materialized cache with def-list and recipeUsers stamps (already installed).");
            return;
        }

        var getter = StrictGetter();
        if (getter == null)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: RecipeDef.get_AllRecipeUsers did not match the exact expected 1.7 signature.");
            return;
        }

        var usersField = AccessTools.Field(typeof(RecipeDef), "recipeUsers");
        if (usersField == null || usersField.FieldType != typeof(List<ThingDef>))
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: RecipeDef.recipeUsers did not match the exact List<ThingDef> 1.7 field.");
            return;
        }

        // BP-07: both stamps come from List<ThingDef>._version; an unsafe
        // probe on this runtime means vanilla fallback, never a stale serve.
        if (Stamps.IsUnsafe<List<ThingDef>>())
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: List<ThingDef>._version did not change on Add/RemoveAt in the Stamps probe; vanilla fallback.");
            return;
        }

        if (Compat.HasForeignOwners(getter, out var reason))
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off (auto-off): RecipeDef.get_AllRecipeUsers is patched by another mod (e.g. YaOpt): " + reason);
            Log.Message("[Portable Performance] RecipeDef.AllRecipeUsers cache auto-off: foreign owner " +
                reason + " (BP-16).");
            return;
        }

        if (!PatchRegistry.TryClaim(getter, Owner, PatchCategory.Cache))
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: RecipeDef.get_AllRecipeUsers is already owned by another local patch.");
            return;
        }

        recipeUsersField = AccessTools.FieldRefAccess<RecipeDef, List<ThingDef>>("recipeUsers");
        telemetrySlot = Telemetry.Register("fish.recipeusers");
        harmony.Patch(getter,
            prefix: new HarmonyMethod(typeof(RecipeDefAllRecipeUsersOptimization), nameof(Prefix)),
            postfix: new HarmonyMethod(typeof(RecipeDefAllRecipeUsersOptimization), nameof(Postfix)));
        installed = true;
        Diagnostics.SetAdvancedStatus(Def.Key,
            "Installed; per-recipe materialized cache, stamps on the def list and recipeUsers.");
    }

    private static void Reset()
    {
        // Entries self-invalidate against the two stamps; only the install
        // latch resets so the next InstallAll re-patches after UnpatchAll.
        installed = false;
    }

    private static bool Prefix(RecipeDef __instance, ref IEnumerable<ThingDef> __result, out bool __state)
    {
        __state = false;
        if (!installed || __instance == null || !UnityData.IsInMainThread)
            return true;

        var entry = caches.GetValue(__instance, static _ => new Entry());
        if (entry.Building)
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        var defs = DefDatabase<ThingDef>.AllDefsListForReading;
        if (defs == null)
            return true;
        var users = recipeUsersField(__instance);
        var defsVersion = Stamps.Version(defs);
        var usersVersion = users == null ? 0 : Stamps.Version(users);

        if (entry.Valid
            && entry.Result != null
            && ReferenceEquals(entry.DefsSource, defs)
            && entry.DefsVersion == defsVersion
            && ReferenceEquals(entry.UsersSource, users)
            && entry.UsersVersion == usersVersion)
        {
            Telemetry.Hit(telemetrySlot);
            __result = new List<ThingDef>(entry.Result);
            return false;
        }

        __state = true;
        Telemetry.Miss(telemetrySlot);
        return true;
    }

    private static void Postfix(RecipeDef __instance, ref IEnumerable<ThingDef> __result, bool __state)
    {
        if (!__state || __instance == null || __result == null)
            return;

        var entry = caches.GetValue(__instance, static _ => new Entry());
        if (entry.Building)
            return;

        entry.Building = true;
        try
        {
            var defsBefore = DefDatabase<ThingDef>.AllDefsListForReading;
            var usersBefore = recipeUsersField(__instance);
            var defsVersionBefore = defsBefore == null ? 0 : Stamps.Version(defsBefore);
            var usersVersionBefore = usersBefore == null ? 0 : Stamps.Version(usersBefore);

            // Materialize now: enumerating the vanilla iterator runs its
            // full def scan exactly once, at getter-call time instead of
            // at the caller's enumeration time.
            var materialized = new List<ThingDef>(__result);

            var defsAfter = DefDatabase<ThingDef>.AllDefsListForReading;
            var usersAfter = recipeUsersField(__instance);
            if (defsBefore != null
                && ReferenceEquals(defsBefore, defsAfter)
                && Stamps.Version(defsAfter) == defsVersionBefore
                && ReferenceEquals(usersBefore, usersAfter)
                && (usersAfter == null
                    ? usersVersionBefore == 0
                    : Stamps.Version(usersAfter) == usersVersionBefore))
            {
                entry.Result = materialized;
                entry.DefsSource = defsAfter;
                entry.DefsVersion = defsVersionBefore;
                entry.UsersSource = usersAfter;
                entry.UsersVersion = usersVersionBefore;
                entry.Valid = true;
            }

            __result = new List<ThingDef>(materialized);
        }
        finally
        {
            entry.Building = false;
        }
    }

    // Exact identity only: instance getter declared on RecipeDef itself,
    // returning IEnumerable<ThingDef> with no parameters.
    private static MethodInfo StrictGetter()
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Instance | BindingFlags.Static;
        foreach (var method in typeof(RecipeDef).GetMethods(flags))
        {
            if (method.Name != "get_AllRecipeUsers"
                || method.DeclaringType != typeof(RecipeDef)
                || method.IsStatic
                || method.ReturnType != typeof(IEnumerable<ThingDef>)
                || method.GetParameters().Length != 0)
            {
                continue;
            }

            return method;
        }

        return null;
    }
}
