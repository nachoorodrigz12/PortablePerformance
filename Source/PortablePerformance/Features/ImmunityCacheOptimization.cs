// Copyright (c) 2021 bradson, (c) 2026 Vortex (Kingfisher)
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
// Adapted from Kingfisher (https://github.com/realloon/Kingfisher, commit
// 7271525e464b018723abe2bc62db95906abdb176) for RimWorld 1.7.
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using Verse;

namespace PortablePerformance;

/// <summary>
/// ImmunityHandler.NeededImmunitiesNow rebuilds the needed-immunity list from the pawn's hediffs on every
/// call, even though the answer only changes when the hediff list itself changes. Kingfisher cached it per
/// handler keyed by the hediff list identity and List&lt;Hediff&gt;._version; without Prepatcher there is no
/// added field on the handler, so the same state is keyed by HediffSet in a ConditionalWeakTable (entries
/// die with the pawn's hediff set).
///
/// Vanilla returns the shared static tmpNeededImmunitiesNow list, refilled on every call; that reused-list
/// semantics is preserved exactly. On a cache hit the tmp list is cleared and refilled from the cached
/// snapshot with AddRange and the vanilla body is skipped. On a miss the vanilla body runs untouched and
/// its result is snapshotted into the cache (Clear/AddRange) only if the hediff list version is unchanged.
/// </summary>
internal sealed class ImmunityCacheOptimization : IAdvancedOptimization
{
    public OptimizationDef GetDef() => Def;

    internal static readonly OptimizationDef Def = new OptimizationDef
    {
        Key = "immunitycache",
        Label = "Cache needed immunities per pawn  (exact)",
        Description = "The list of diseases a pawn still needs immunity to was rebuilt every call. Now it is " +
                      "reused until the pawn's hediff list changes; same list contents, same shared result list.",
        DefaultOn = true,
        Install = Install,
        Reset = Reset,
    };

    private const string Owner = nameof(ImmunityCacheOptimization);

    internal sealed class State
    {
        public List<Hediff> Hediffs;
        public int Version = -1;
        public readonly List<ImmunityHandler.ImmunityInfo> Infos = new List<ImmunityHandler.ImmunityInfo>();
    }

    internal sealed class PendingFill
    {
        public State State;
        public List<Hediff> Hediffs;
        public int Version;
    }

    private static ConditionalWeakTable<HediffSet, State> cache = new ConditionalWeakTable<HediffSet, State>();

    // Strong root: the FishCacheGc bag only holds weak references, and the
    // instances AdvancedFeatures.RegisterAll creates are not kept alive.
    private sealed class CachePurger : IPurgeable
    {
        public void Purge(Thing thing) => ImmunityCacheOptimization.Purge(thing);
    }

    private static readonly CachePurger purger = new();

    /// <summary>
    /// FishCacheGc calls this when the pawn despawns or is destroyed. The CWT
    /// entry would die with the pawn's HediffSet anyway; dropping it eagerly
    /// frees the immunity snapshot before the next GC run.
    /// </summary>
    internal static void Purge(Thing thing)
    {
        if (thing is Pawn pawn && pawn.health != null && pawn.health.hediffSet != null)
            cache.Remove(pawn.health.hediffSet);
    }

    // Resolved and type-checked in Install; null until a valid 1.7 shape is confirmed.
    private static AccessTools.FieldRef<List<ImmunityHandler.ImmunityInfo>> tmpNeededImmunitiesNow;
    private static CompatibilityGuard compatibility;

    [ThreadStatic]
    private static bool filling;

    private static bool Enabled()
    {
        var settings = PortablePerformanceMod.Settings;
        return settings != null && settings.GetAdvanced(Def.Key, Def.DefaultOn);
    }

    private static void Off(string reason)
    {
        Diagnostics.SetAdvancedStatus(Def.Key, "Off: " + reason);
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

        // Literal name: the 1.7 method is not relied on being public, so nameof() must not be used here.
        var target = AccessTools.Method(typeof(ImmunityHandler), "NeededImmunitiesNow", Type.EmptyTypes);
        var targetMethod = target as MethodInfo;
        var tmpField = AccessTools.Field(typeof(ImmunityHandler), "tmpNeededImmunitiesNow");

        if (targetMethod == null
            || targetMethod.DeclaringType != typeof(ImmunityHandler)
            || targetMethod.IsStatic
            || targetMethod.ReturnType != typeof(List<ImmunityHandler.ImmunityInfo>)
            || targetMethod.GetParameters().Length != 0
            || !IsExactField(tmpField, typeof(List<ImmunityHandler.ImmunityInfo>), true))
        {
            Off("ImmunityHandler.NeededImmunitiesNow or tmpNeededImmunitiesNow "
                + "did not match the exact 1.7 shape.");
            return;
        }

        // L7.5b/4.1: el stamp se lee via Core/Stamps; si la sonda marca el
        // tipo Unsafe, la feature no parchea y cae a vanilla (sin reconstruir).
        if (Stamps.IsUnsafe<Hediff>())
        {
            Off("List<Hediff>._version did not change on Add/RemoveAt in the Stamps probe; vanilla fallback.");
            return;
        }

        if (Compat.HasForeignOwners(target, out var reason))
        {
            Off($"ImmunityHandler.NeededImmunitiesNow is patched by {reason}.");
            return;
        }

        if (!PatchRegistry.TryClaim(target, Owner))
        {
            Off("ImmunityHandler.NeededImmunitiesNow is owned by another Portable Performance patch.");
            return;
        }

        tmpNeededImmunitiesNow = AccessTools.StaticFieldRefAccess<List<ImmunityHandler.ImmunityInfo>>(tmpField);
        compatibility = Compat.GetGuard(Owner, target);
        cache = new ConditionalWeakTable<HediffSet, State>();
        filling = false;

        harmony.Patch(target,
            prefix: new HarmonyMethod(typeof(ImmunityCacheOptimization), nameof(Prefix)),
            postfix: new HarmonyMethod(typeof(ImmunityCacheOptimization), nameof(Postfix)),
            finalizer: new HarmonyMethod(typeof(ImmunityCacheOptimization), nameof(Finalizer)));

        Diagnostics.SetAdvancedStatus(Def.Key,
            "Installed; needed immunities cached per HediffSet by hediff list version.");

        FishCacheGc.Register(purger);
    }

    private static void Reset()
    {
        cache = new ConditionalWeakTable<HediffSet, State>();
        filling = false;
        tmpNeededImmunitiesNow = null;
        compatibility = null;
    }

    private static bool GuardAllows()
    {
        string reason = null;
        if (compatibility == null || !compatibility.Allows(out reason))
        {
            var status = "Off: " + (reason ?? "Immunity compatibility check could not complete.");
            if (!Diagnostics.AdvancedStatus.TryGetValue(Def.Key, out var current) || current != status)
                Diagnostics.SetAdvancedStatus(Def.Key, status);
            return false;
        }
        return true;
    }

    public static bool Prefix(
        ImmunityHandler __instance,
        ref List<ImmunityHandler.ImmunityInfo> __result,
        out PendingFill __state)
    {
        __state = null;
        if (__instance == null || __instance.pawn == null || __instance.pawn.health == null
            || !Enabled() || !UnityData.IsInMainThread || filling
            || tmpNeededImmunitiesNow == null
            || !GuardAllows())
            return true;

        var hediffSet = __instance.pawn.health.hediffSet;
        if (hediffSet == null)
            return true;
        var hediffs = hediffSet.hediffs;
        if (hediffs == null)
            return true;

        var state = cache.GetValue(hediffSet, static _ => new State());
        var version = Stamps.Version(hediffs);

        if (state.Hediffs == hediffs && state.Version == version)
        {
            var tmp = tmpNeededImmunitiesNow();
            if (tmp == null)
                return true;
            tmp.Clear();
            tmp.AddRange(state.Infos);
            __result = tmp;
            return false;
        }

        __state = new PendingFill { State = state, Hediffs = hediffs, Version = version };
        filling = true;
        return true;
    }

    public static void Postfix(
        ImmunityHandler __instance,
        List<ImmunityHandler.ImmunityInfo> __result,
        PendingFill __state)
    {
        if (__state == null || __result == null)
            return;
        // The hediff list changed while vanilla ran; do not mark the snapshot clean.
        if (Stamps.Version(__state.Hediffs) != __state.Version)
            return;

        __state.State.Infos.Clear();
        __state.State.Infos.AddRange(__result);
        __state.State.Hediffs = __state.Hediffs;
        __state.State.Version = __state.Version;
    }

    public static void Finalizer(PendingFill __state)
    {
        if (__state != null)
            filling = false;
    }
}
