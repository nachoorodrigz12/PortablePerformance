// Copyright (c) 2023 bradson
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
//
// Portable Performance adaptation for RimWorld 1.7 (BP-15,
// documentacion/04_plan/PLAN_MAESTRO.md section 1.3 A*06). Concept and target selection
// come from Performance-Fish ThingDefPatches (BaseMarketValue); the
// reimplementation below is written from the verified vanilla 1.7 IL (no
// Performance-Fish source line is copied), and the epoch invalidation,
// re-entry guard and skip diagnostics are original code.
//
// Evidencia verificada (1.7.5028): ThingDef.get_BaseMarketValue consta de
// 5 instrucciones y llama GetStatValueAbstract(this, StatDefOf.MarketValue,
// null). StatUtility.SetStatValueInList modifica StatModifier.value
// in-place (no mueve _version de statBases), por lo que un stamp de lista
// no detectaria el cambio: la invalidacion correcta es el epoch de
// FishStatCache, cuyo postfix sobre SetStatBaseValue ya esta instalado.
// La recursion es posible via StatWorker_MarketValue.CalculatedBaseMarketValue
// sobre ingredientes, de ahi el guard de reentrada por def de abajo.

using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Verse;

namespace PortablePerformance;

/// <summary>
/// A*06 (plan section 1.3, BP-15): memoizes <c>ThingDef.BaseMarketValue</c>
/// per def in a ConditionalWeakTable, invalidated by the
/// <see cref="FishStatCache"/> epoch (its postfix on SetStatBaseValue is the
/// only writer hook this memo needs, because the getter is a pure function
/// of the def's stat bases). The prefix serves hits and marks misses; the
/// postfix stores the vanilla result only if the epoch did not move while
/// the value was being computed. A per-entry Evaluating flag is the
/// re-entry guard: a nested read of the same def (ingredient recursion
/// through CalculatedBaseMarketValue) falls through to vanilla instead of
/// serving a half-computed entry, while reads of other defs still serve.
///
/// Depends on the Fish stat cache being ON: without its epoch postfix a
/// SetStatBaseValue would leave this memo stale, so when the stat cache is
/// disabled in settings this feature documents the skip and installs
/// nothing (vanilla runs untouched).
/// </summary>
internal sealed class ThingDefBaseMarketValueOptimization : IAdvancedOptimization
{
    public OptimizationDef GetDef() => Def;

    internal static readonly OptimizationDef Def = new OptimizationDef
    {
        Key = "basemarketvalue",
        Label = "ThingDef.BaseMarketValue memo  (exact)",
        Description = "Planned: memoize ThingDef.BaseMarketValue per def. The 1.7 getter is a thin call to " +
                      "GetStatValueAbstract(MarketValue), and SetStatBaseValue already bumps the FishStatCache " +
                      "epoch, so the memo invalidates exactly on stat changes. A re-entry guard covers recursion " +
                      "through CalculatedBaseMarketValue (ingredients). Requires the Fish stat cache ON; with it " +
                      "OFF this feature skips itself instead of serving stale values.",
        DefaultOn = true,
        Install = Install,
        Reset = Reset,
    };

    private const string Owner = "FishThingDefCache";

    private sealed class Entry
    {
        internal float Value;
        internal int Generation = -1;
        internal int EvaluatingGeneration;
        internal bool HasValue;
        internal bool Evaluating;
    }

    private static readonly ConditionalWeakTable<ThingDef, Entry> caches = new();
    private static CompatibilityGuard compatibility;
    private static int telemetrySlot = -1;
    private static bool installed;

    private static void Install(Harmony harmony)
    {
        if (installed)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Installed; per-def memo invalidated by the FishStatCache epoch (already installed).");
            return;
        }

        if (PortablePerformanceMod.Settings == null || !PortablePerformanceMod.Settings.EnableFishStatCache)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: the Fish stat cache is disabled in settings. This memo invalidates on its epoch " +
                "(the SetStatBaseValue postfix); without it, a stat change would serve a stale market " +
                "value, so vanilla runs untouched (SKIP-DOCUMENTADO, BP-15).");
            Log.Warning("[Portable Performance] ThingDef.BaseMarketValue memo skipped: Fish stat cache is OFF " +
                "(SKIP-DOCUMENTADO, BP-15).");
            return;
        }

        // P1-3 (L11): el setting puede estar ON y aun asi el cache no haberse
        // instalado (firma distinta u otro dueño Harmony sobre el getter o el
        // setter de stats). Sin el postfix, el epoch no avanza en partida y
        // este memo serviria valores stale: se registra el skip y vanilla
        // corre intacta.
        if (!FishStatCache.Installed)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: the Fish stat cache did not install (settings, signature or another Harmony owner); " +
                "this memo invalidates on its epoch, so vanilla runs untouched (SKIP-DOCUMENTADO, BP-15).");
            Log.Warning("[Portable Performance] ThingDef.BaseMarketValue memo skipped: Fish stat cache did not " +
                "install (SKIP-DOCUMENTADO, BP-15).");
            return;
        }

        var getter = StrictGetter();
        if (getter == null)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: ThingDef.get_BaseMarketValue did not match the exact expected 1.7 signature.");
            return;
        }

        if (Compat.HasForeignOwners(getter, out var reason))
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: ThingDef.get_BaseMarketValue is patched by another mod: " + reason);
            return;
        }

        if (!PatchRegistry.TryClaim(getter, Owner, PatchCategory.Cache))
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: ThingDef.get_BaseMarketValue is already owned by another local patch.");
            return;
        }

        telemetrySlot = Telemetry.Register("fish.basemarketvalue");
        compatibility = Compat.GetGuard(Owner, getter);
        harmony.Patch(getter,
            prefix: new HarmonyMethod(typeof(ThingDefBaseMarketValueOptimization), nameof(Prefix)),
            postfix: new HarmonyMethod(typeof(ThingDefBaseMarketValueOptimization), nameof(Postfix)));
        installed = true;
        Diagnostics.SetAdvancedStatus(Def.Key,
            "Installed; per-def memo invalidated by the FishStatCache epoch, re-entry guarded.");
    }

    private static void Reset()
    {
        // Entries self-invalidate against FishStatCache.Generation, which
        // RefreshPatches already bumps; only the install latch resets so
        // the next InstallAll re-patches after UnpatchAll.
        installed = false;
    }

    private static bool Prefix(ThingDef __instance, ref float __result, out bool __state)
    {
        __state = false;
        if (!installed
            || PortablePerformanceMod.Settings == null
            || !PortablePerformanceMod.Settings.EnableFishStatCache
            || !UnityData.IsInMainThread)
        {
            return true;
        }

        string reason = null;
        if (compatibility == null || !compatibility.Allows(out reason))
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off (runtime): " + (reason ?? "the stat compatibility guard could not complete."));
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        var entry = caches.GetValue(__instance, static _ => new Entry());
        if (entry.Evaluating)
        {
            // Re-entry on the same def (ingredient recursion): run vanilla.
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        var generation = FishStatCache.Generation;
        if (entry.HasValue && entry.Generation == generation)
        {
            Telemetry.Hit(telemetrySlot);
            __result = entry.Value;
            return false;
        }

        entry.Evaluating = true;
        entry.EvaluatingGeneration = generation;
        __state = true;
        Telemetry.Miss(telemetrySlot);
        return true;
    }

    private static void Postfix(ThingDef __instance, float __result, bool __state)
    {
        if (!__state)
            return;

        var entry = caches.GetValue(__instance, static _ => new Entry());
        entry.Evaluating = false;
        // Store only if the epoch did not move while vanilla computed; a
        // SetStatBaseValue in between would make the captured value stale.
        if (entry.EvaluatingGeneration == FishStatCache.Generation)
        {
            entry.Value = __result;
            entry.Generation = entry.EvaluatingGeneration;
            entry.HasValue = true;
        }
    }

    // Exact identity only: a public or non-public instance getter declared
    // on ThingDef itself, returning float with no parameters. No binder
    // leniency (no assignable-type fallback), per the L3 pattern.
    private static MethodInfo StrictGetter()
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Instance | BindingFlags.Static;
        foreach (var method in typeof(ThingDef).GetMethods(flags))
        {
            if (method.Name != "get_BaseMarketValue"
                || method.DeclaringType != typeof(ThingDef)
                || method.IsStatic
                || method.ReturnType != typeof(float)
                || method.GetParameters().Length != 0)
            {
                continue;
            }

            return method;
        }

        return null;
    }
}
