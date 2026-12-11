// Bus de eventos por Thing (BP-05, documentacion/04_plan/PLAN_MAESTRO.md §4.1).
//
// Firmas verificadas en 1.7.5028 (historico: planes/ENCARGO_L2A_IMPL.md, volcado en L10):
//   Thing.SpawnSetup(Map, bool), Thing.DeSpawn(DestroyMode),
//   Thing.Destroy(DestroyMode), Thing.Spawned; Pawn declara el override
//   Destroy(DestroyMode) y Pawn.Kill llama a Verse.Thing::Destroy.
// NO usar ThingGrid.RegisterInCell/DeregisterInCell como disparador de
// DeSpawn: se disparan en cada movimiento/rotación, no solo spawn/despawn.

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using HarmonyLib;
using RimWorld;
using Verse;

namespace PortablePerformance;

/// <summary>
/// Global Spawned/DeSpawned/Destroyed events for things, without an injected
/// field: per-thing state lives in a ConditionalWeakTable token. Dispatch
/// happens only on the main thread and reads a volatile multicast snapshot, so
/// raising allocates nothing. Subscriptions are idempotent: adding the same
/// delegate twice keeps a single entry, so RefreshPatches can re-subscribe
/// without duplication.
/// </summary>
internal static class FishThingEvents
{
    private const string Owner = nameof(FishThingEvents);

    /// <summary>
    /// Per-thing state. In L2a it only carries the destroy latch that keeps
    /// Destroyed firing once per thing even when both the Pawn.Destroy and
    /// Thing.Destroy hooks run for the same pawn. The entry is discarded when
    /// the thing is destroyed.
    /// </summary>
    private sealed class Token
    {
        internal int Destroyed;
    }

    private static readonly object gate = new();
    private static readonly HashSet<Action<Thing>> spawnedHandlers = new();
    private static readonly HashSet<Action<Thing>> despawnedHandlers = new();
    private static readonly HashSet<Action<Thing>> destroyedHandlers = new();

    // Multicast snapshots rebuilt only when a handler is (un)subscribed.
    private static Action<Thing> spawnedSnapshot;
    private static Action<Thing> despawnedSnapshot;
    private static Action<Thing> destroyedSnapshot;

    private static ConditionalWeakTable<Thing, Token> tokens = new();

    internal static bool Installed { get; private set; }

    internal static event Action<Thing> Spawned
    {
        add => AddHandler(spawnedHandlers, value, ref spawnedSnapshot);
        remove => RemoveHandler(spawnedHandlers, value, ref spawnedSnapshot);
    }

    internal static event Action<Thing> DeSpawned
    {
        add => AddHandler(despawnedHandlers, value, ref despawnedSnapshot);
        remove => RemoveHandler(despawnedHandlers, value, ref despawnedSnapshot);
    }

    internal static event Action<Thing> Destroyed
    {
        add => AddHandler(destroyedHandlers, value, ref destroyedSnapshot);
        remove => RemoveHandler(destroyedHandlers, value, ref destroyedSnapshot);
    }

    private static void AddHandler(HashSet<Action<Thing>> handlers, Action<Thing> value, ref Action<Thing> snapshot)
    {
        if (value == null)
            return;

        lock (gate)
        {
            if (!handlers.Add(value))
                return;

            Volatile.Write(ref snapshot, Combine(handlers));
        }
    }

    private static void RemoveHandler(HashSet<Action<Thing>> handlers, Action<Thing> value, ref Action<Thing> snapshot)
    {
        if (value == null)
            return;

        lock (gate)
        {
            if (!handlers.Remove(value))
                return;

            Volatile.Write(ref snapshot, Combine(handlers));
        }
    }

    private static Action<Thing> Combine(HashSet<Action<Thing>> handlers)
    {
        Action<Thing> combined = null;
        foreach (var handler in handlers)
            combined += handler;

        return combined;
    }

    private static bool IsExactInstanceMethod(MethodBase method, Type declaringType, Type returnType, params Type[] parameterTypes)
    {
        if (method is not MethodInfo info
            || info.DeclaringType != declaringType
            || info.IsStatic
            || info.ReturnType != returnType)
        {
            return false;
        }

        var parameters = info.GetParameters();
        if (parameters.Length != parameterTypes.Length)
            return false;

        for (int i = 0; i < parameters.Length; i++)
        {
            if (parameters[i].ParameterType != parameterTypes[i])
                return false;
        }

        return true;
    }

    internal static void Install(Harmony harmony)
    {
        var spawnSetup = AccessTools.Method(
            typeof(Thing),
            nameof(Thing.SpawnSetup),
            new[] { typeof(Map), typeof(bool) });
        var deSpawn = AccessTools.Method(
            typeof(Thing),
            nameof(Thing.DeSpawn),
            new[] { typeof(DestroyMode) });
        var destroy = AccessTools.Method(
            typeof(Thing),
            nameof(Thing.Destroy),
            new[] { typeof(DestroyMode) });
        var pawnDestroy = AccessTools.Method(
            typeof(Pawn),
            nameof(Pawn.Destroy),
            new[] { typeof(DestroyMode) });

        if (!IsExactInstanceMethod(spawnSetup, typeof(Thing), typeof(void), typeof(Map), typeof(bool))
            || !IsExactInstanceMethod(deSpawn, typeof(Thing), typeof(void), typeof(DestroyMode))
            || !IsExactInstanceMethod(destroy, typeof(Thing), typeof(void), typeof(DestroyMode)))
        {
            Log.Warning(
                "[Portable Performance] Thing event bus is off: Thing.SpawnSetup(Map,bool), Thing.DeSpawn(DestroyMode) or Thing.Destroy(DestroyMode) did not match the exact 1.7 signature.");
            return;
        }

        if (Compat.HasForeignOwners(spawnSetup, out var reason)
            || Compat.HasForeignOwners(deSpawn, out reason)
            || Compat.HasForeignOwners(destroy, out reason))
        {
            Log.Message("[Portable Performance] Thing event bus is off: a lifecycle method is patched by another mod: " + reason);
            return;
        }

        if (!PatchRegistry.TryClaim(spawnSetup, Owner)
            || !PatchRegistry.TryClaim(deSpawn, Owner)
            || !PatchRegistry.TryClaim(destroy, Owner))
            return;

        // Pawn.Destroy is a redundancy hook: pawns still reach the patched
        // Thing.Destroy through the base call, so a missing or foreign-owned
        // override only logs and leaves the core bus in place.
        var pawnHookReady = IsExactInstanceMethod(pawnDestroy, typeof(Pawn), typeof(void), typeof(DestroyMode));
        if (pawnHookReady && Compat.HasForeignOwners(pawnDestroy, out reason))
            pawnHookReady = false;
        if (!pawnHookReady)
        {
            Log.Message(
                "[Portable Performance] Pawn.Destroy(DestroyMode) hook skipped; pawns keep raising Destroyed through the base call: "
                + (pawnDestroy == null ? "override not found." : "patched by " + reason + "."));
        }
        else if (!PatchRegistry.TryClaim(pawnDestroy, Owner))
        {
            pawnHookReady = false;
        }

        // RefreshPatches reapplies after UnpatchAll: drop stale per-thing
        // state and rebuild the handler snapshots so nothing survives a
        // reinstall. Subscriptions are idempotent, so FishCacheGc.Install
        // re-subscribes the same delegates without duplication.
        Volatile.Write(ref tokens, new ConditionalWeakTable<Thing, Token>());
        lock (gate)
        {
            spawnedSnapshot = Combine(spawnedHandlers);
            despawnedSnapshot = Combine(despawnedHandlers);
            destroyedSnapshot = Combine(destroyedHandlers);
        }

        harmony.Patch(spawnSetup,
            postfix: new HarmonyMethod(typeof(FishThingEvents), nameof(SpawnSetupPostfix)));
        harmony.Patch(deSpawn,
            prefix: new HarmonyMethod(typeof(FishThingEvents), nameof(DeSpawnPrefix)),
            postfix: new HarmonyMethod(typeof(FishThingEvents), nameof(DeSpawnPostfix)));
        harmony.Patch(destroy,
            prefix: new HarmonyMethod(typeof(FishThingEvents), nameof(DestroyPrefix)),
            postfix: new HarmonyMethod(typeof(FishThingEvents), nameof(DestroyPostfix)));

        if (pawnHookReady)
            harmony.Patch(pawnDestroy,
                postfix: new HarmonyMethod(typeof(FishThingEvents), nameof(PawnDestroyPostfix)));

        Installed = true;
    }

    // Dispatch is main-thread only; off-thread calls do not touch anything.

    private static void RaiseSpawned(Thing thing)
    {
        if (!UnityData.IsInMainThread)
            return;

        Volatile.Read(ref spawnedSnapshot)?.Invoke(thing);
    }

    private static void RaiseDeSpawned(Thing thing)
    {
        if (!UnityData.IsInMainThread)
            return;

        Volatile.Read(ref despawnedSnapshot)?.Invoke(thing);
    }

    private static bool IsDestroyLatched(Thing thing)
        => tokens.TryGetValue(thing, out var token) && Volatile.Read(ref token.Destroyed) != 0;

    private static void RaiseDestroyed(Thing thing)
    {
        if (!UnityData.IsInMainThread)
            return;

        var token = tokens.GetValue(thing, static _ => new Token());
        if (Interlocked.Exchange(ref token.Destroyed, 1) != 0)
            return;

        // The token is discarded on destroy; nothing per-thing survives it.
        tokens.Remove(thing);
        Volatile.Read(ref destroyedSnapshot)?.Invoke(thing);
    }

    // Thing.SpawnSetup(Map, bool) postfix: the derived overrides call the
    // base, so every spawned thing passes through here.
    private static void SpawnSetupPostfix(Thing __instance)
    {
        if (__instance.Spawned)
            RaiseSpawned(__instance);
    }

    // Thing.DeSpawn(DestroyMode) prefix+postfix: Spawned is already false in
    // the postfix, so the prefix captures whether this was a real despawn.
    private static void DeSpawnPrefix(Thing __instance, out bool __state)
        => __state = __instance.Spawned;

    private static void DeSpawnPostfix(Thing __instance, bool __state)
    {
        if (__state)
            RaiseDeSpawned(__instance);
    }

    // Thing.Destroy(DestroyMode) prefix+postfix, once per thing via the token
    // latch: repeated or already-latched calls do not raise again.
    private static void DestroyPrefix(Thing __instance, out bool __state)
        => __state = !IsDestroyLatched(__instance);

    private static void DestroyPostfix(Thing __instance, bool __state)
    {
        if (__state)
            RaiseDestroyed(__instance);
    }

    // Pawn.Destroy(DestroyMode) postfix with the same latch: the Pawn -> base
    // chain cannot raise Destroyed twice for the same pawn.
    private static void PawnDestroyPostfix(Pawn __instance)
        => RaiseDestroyed(__instance);
}
