// Evicción de cachés por Thing (BP-06, documentacion/04_plan/PLAN_MAESTRO.md §4.2).
//
// Purga por evento (DeSpawned/Destroyed del bus) más purga perezosa para
// rebuilds. Sin tick global, sin GC.Collect, sin GameComponent: los purgers
// viven en una bolsa débil, igual que FishCacheEngine.caches, para no mantener
// cachés vivas después de que su dueño desapareció.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using Verse;

namespace PortablePerformance;

internal interface IPurgeable
{
    void Purge(Thing thing);
}

/// <summary>
/// Registry of per-thing cache purgers. Caches with a Thing/Pawn/comp key
/// register here and get Purge(thing) called when that thing despawns or is
/// destroyed. Register is idempotent (dedup by reference), so feature installs
/// can run again after RefreshPatches without duplicating purgers.
///
/// Cachés NO registradas (motivo; ninguna tiene clave Thing):
/// - FishCacheEngine (ByMap/ByInt/ByReference*/ByIndex/CellGrid/BitCellGrid):
///   claves Map/int/instancias; ClearAll por toggle/AssemblyLoad ya las cubre.
/// - FishCellGridOptimizations (SpatialCellCache): por Map y celda; su
///   invalidación corre por los hooks de ThingGrid.Register/Deregister.
/// - FishDeepScannerCache: ByMap&lt;List&lt;Building&gt;&gt; + CWT por ListerBuildings;
///   invalida por ListerBuildings.Add/Remove.
/// - FishStatCache: ConditionalWeakTable&lt;BuildableDef,...&gt; — clave Def.
/// - FishDefDatabaseCache: claves Def/type, sin estado por Thing.
/// - FishReflectionLookupCache: claves tipo/miembro, sin estado por Thing.
/// - FishAccessToolsCache: nivel ensamblado, sin estado por Thing.
/// - FishCacheEngine.ByMap: la CWT muere con el Map; sin clave Thing.
/// </summary>
internal static class FishCacheGc
{
    // (System.WeakReference: Verse also declares a WeakReference<T>.)
    private static readonly ConcurrentBag<System.WeakReference<IPurgeable>> purgers = new();
    private static readonly object gate = new();
    private static int purging;

    internal static long Purges;
    internal static long LazyPurges;

    internal static void Install()
    {
        // The bus installs first in FishPatchBootstrap; without it there are
        // no events to subscribe to and this stays dormant.
        if (!FishThingEvents.Installed)
            return;

        // Idempotent: the bus dedups the same delegate, so a RefreshPatches
        // re-subscribe does not duplicate handlers.
        FishThingEvents.DeSpawned += OnThingDeSpawned;
        FishThingEvents.Destroyed += OnThingDestroyed;
    }

    /// <summary>
    /// Lazy purge for rebuild paths: a cache that rebuilds an entry can report
    /// the dead thing that left the previous one stale.
    /// </summary>
    internal static void LazyPurge(Thing thing) => RunPurge(thing, lazy: true);

    /// <summary>Idempotent by reference: registering the same purger twice keeps one entry.</summary>
    internal static void Register(IPurgeable purger)
    {
        if (purger == null)
            return;

        lock (gate)
        {
            var live = DrainLive();
            if (!ContainsReference(live, purger))
                live.Add(new System.WeakReference<IPurgeable>(purger));

            foreach (var reference in live)
                purgers.Add(reference);
        }
    }

    private static void OnThingDeSpawned(Thing thing) => RunPurge(thing, lazy: false);

    private static void OnThingDestroyed(Thing thing) => RunPurge(thing, lazy: false);

    private static void RunPurge(Thing thing, bool lazy)
    {
        if (thing == null || !UnityData.IsInMainThread)
            return;

        // Reentrada: un purger no debe re-disparar la purga en curso; la
        // pasada exterior ya drena y republisha.
        if (Interlocked.Exchange(ref purging, 1) != 0)
            return;

        try
        {
            // Drenar, filtrar vivas, dedup; el dispatch usa ese arreglo local
            // (L11 P2-6: el campo snapshot volatil se escribia y nunca se leia).
            System.WeakReference<IPurgeable>[] references;
            lock (gate)
            {
                var live = DrainLive();
                foreach (var reference in live)
                    purgers.Add(reference);

                references = live.ToArray();
            }

            if (references.Length == 0)
                return;

            if (lazy)
                Interlocked.Increment(ref LazyPurges);
            else
                Interlocked.Increment(ref Purges);

            foreach (var reference in references)
            {
                if (!reference.TryGetTarget(out var purger))
                    continue;

                try
                {
                    purger.Purge(thing);
                }
                catch (Exception ex)
                {
                    Log.Warning("[Portable Performance] cache purge failed for " + purger.GetType().Name + ": " + ex);
                }
            }
        }
        finally
        {
            Volatile.Write(ref purging, 0);
        }
    }

    // Caller holds the gate.
    private static List<System.WeakReference<IPurgeable>> DrainLive()
    {
        var live = new List<System.WeakReference<IPurgeable>>();
        while (purgers.TryTake(out var reference))
        {
            if (reference.TryGetTarget(out var target) && !ContainsReference(live, target))
                live.Add(reference);
        }

        return live;
    }

    private static bool ContainsReference(List<System.WeakReference<IPurgeable>> live, IPurgeable target)
    {
        for (int i = 0; i < live.Count; i++)
        {
            if (live[i].TryGetTarget(out var existing) && ReferenceEquals(existing, target))
                return true;
        }

        return false;
    }
}
