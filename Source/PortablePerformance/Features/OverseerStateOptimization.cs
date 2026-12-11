// Adapted from Free Performance (MIT, Brage Evjen) for RimWorld 1.7.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using Verse;

namespace PortablePerformance;

/// <summary>
/// CompOverseerSubject.State ("is this mech controlled by its mechanitor?") is asked every tick by each mech's
/// CompTick (twice, through CanGoFeral) and by IsColonyMechPlayerControlled, which forbidden checks and many
/// others call. Each time it scans the mech's relations for its overseer and then searches the mechanitor's
/// controlled-mech list.
///
/// The answer depends only on: the mech's direct-relation list (the DirectPawnRelation objects are fixed after
/// construction), the overseer's mechanitor tracker, and that tracker's controlled-pawn list. The cache is reused
/// only while both lists are the same objects with the same List._version and the tracker is the same, so it is
/// exact. Nothing is cached while a save is loading (cross-references are filled in without a version change).
///
/// CompTick fast path: when the mech is overseen (or not spawned) and has no "needs overseer" effecter, vanilla
/// CompTick does nothing (CanGoFeral is false), so it is skipped.
/// </summary>
internal sealed class OverseerStateOptimization : IAdvancedOptimization
{
    public OptimizationDef GetDef() => Def;

    internal static readonly OptimizationDef Def = new OptimizationDef
    {
        Key = "overseer",
        Label = "Cache mech control state  (exact)",
        Description = "Mechs check every tick whether their mechanitor still controls them. This remembers the answer " +
                      "until the mech's relations or the mechanitor's list of mechs actually change.",
        DefaultOn = true,
        Install = Install,
        Reset = Reset,
    };

    private const string Owner = "OverseerStateOptimization";

    private sealed class Entry
    {
        public List<DirectPawnRelation> Relations;
        public int RelationsVersion;
        public Pawn Overseer;
        public Pawn_MechanitorTracker Tracker;
        public List<Pawn> Controlled;
        public int ControlledVersion;
        public OverseerSubjectState State;
    }

    /// <summary>Identity comparer: Thing.GetHashCode changes when an ID is assigned, and Pawn.Equals compares defs and IDs.</summary>
    private sealed class RefEqComparer : IEqualityComparer<CompOverseerSubject>
    {
        public bool Equals(CompOverseerSubject a, CompOverseerSubject b) => ReferenceEquals(a, b);
        public int GetHashCode(CompOverseerSubject o) => RuntimeHelpers.GetHashCode(o);
    }

    private static readonly Dictionary<CompOverseerSubject, Entry> cache =
        new Dictionary<CompOverseerSubject, Entry>(new RefEqComparer());

    // Strong root: the FishCacheGc bag only holds weak references, and the
    // instances AdvancedFeatures.RegisterAll creates are not kept alive.
    private sealed class CachePurger : IPurgeable
    {
        public void Purge(Thing thing) => OverseerStateOptimization.Purge(thing);
    }

    private static readonly CachePurger purger = new();

    /// <summary>
    /// FishCacheGc calls this when a thing despawns or is destroyed. The cache
    /// keys comps, so the entries whose parent thing is gone are the stale
    /// ones (the dictionary holds them strongly; without the purge they leak).
    /// </summary>
    internal static void Purge(Thing thing)
    {
        if (thing == null)
            return;

        List<CompOverseerSubject> stale = null;
        foreach (var pair in cache)
        {
            if (ReferenceEquals(pair.Key.parent, thing))
                (stale ??= new List<CompOverseerSubject>()).Add(pair.Key);
        }

        if (stale != null)
            foreach (var comp in stale)
                cache.Remove(comp);
    }

    private static AccessTools.FieldRef<CompOverseerSubject, Effecter> effect;
    private static FieldInfo debugDisableField;
    private static CompatibilityGuard compatibility;

    private static void Install(Harmony harmony)
    {
        var stateGetter = AccessTools.PropertyGetter(typeof(CompOverseerSubject), nameof(CompOverseerSubject.State));
        var compTick = AccessTools.Method(typeof(CompOverseerSubject), nameof(CompOverseerSubject.CompTick));
        var relationsMethod = AccessTools.Method(
            typeof(Pawn_RelationsTracker),
            nameof(Pawn_RelationsTracker.GetFirstDirectRelationPawn),
            new[] { typeof(PawnRelationDef) });
        var controlledGetter = AccessTools.PropertyGetter(typeof(Pawn_MechanitorTracker), nameof(Pawn_MechanitorTracker.ControlledPawns));
        if (!(stateGetter is MethodInfo stateMethod)
            || stateMethod.ReturnType != typeof(OverseerSubjectState)
            || stateMethod.GetParameters().Length != 0
            || !(compTick is MethodInfo compTickMethod)
            || compTickMethod.ReturnType != typeof(void)
            || compTickMethod.GetParameters().Length != 0
            || !(relationsMethod is MethodInfo relationsInfo)
            || relationsInfo.ReturnType != typeof(Pawn)
            || !relationsInfo.GetParameters().Select(parameter => parameter.ParameterType).SequenceEqual(new[] { typeof(PawnRelationDef) })
            || !(controlledGetter is MethodInfo controlledMethod)
            || controlledMethod.ReturnType != typeof(List<Pawn>)
            || controlledMethod.GetParameters().Length != 0)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: CompOverseerSubject.State/CompTick, Pawn_RelationsTracker.GetFirstDirectRelationPawn(PawnRelationDef) or Pawn_MechanitorTracker.ControlledPawns did not match the exact expected signature.");
            return;
        }

        var effectField = AccessTools.Field(typeof(CompOverseerSubject), "effect");
        var debugField = AccessTools.Field(typeof(CompOverseerSubject), "debugDisableNeedsOverseerEffect");
        if (effectField == null || effectField.FieldType != typeof(Effecter) || effectField.IsStatic
            || debugField == null || debugField.FieldType != typeof(bool) || !debugField.IsStatic)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: CompOverseerSubject.effect/debugDisableNeedsOverseerEffect did not match the exact expected field.");
            return;
        }

        // L7.5b/4.1: los stamps se leen via Core/Stamps; si la sonda marca
        // alguno de los dos tipos Unsafe, la feature no parchea y cae a
        // vanilla (sin reconstruir).
        if (Stamps.IsUnsafe<DirectPawnRelation>() || Stamps.IsUnsafe<Pawn>())
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: List<DirectPawnRelation>._version or List<Pawn>._version did not change on Add/RemoveAt in the Stamps probe; vanilla fallback.");
            return;
        }

        // Other mods may adjust State after vanilla (Fortified Features: state-controlled mechs count as overseen);
        // the cache stores vanilla's value first and their postfix runs on it every time, as without this mod.
        // Foreign prefixes/transpilers/finalizers on State still switch the optimization off.
        if (HasBlockingForeignOwners(stateGetter, out var reason)
            || Compat.HasForeignOwners(compTick, out reason)
            || Compat.HasForeignOwners(relationsMethod, out reason)
            || Compat.HasForeignOwners(controlledGetter, out reason))
        {
            Diagnostics.SetAdvancedStatus(Def.Key, "Off: a guarded overseer method is patched by another mod: " + reason);
            return;
        }

        effect = AccessTools.FieldRefAccess<CompOverseerSubject, Effecter>("effect");
        debugDisableField = debugField;
        compatibility = Compat.GetGuard(Owner, compTick, relationsMethod, controlledGetter);
        if (!PatchRegistry.TryClaim(stateGetter, Owner) || !PatchRegistry.TryClaim(compTick, Owner))
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: CompOverseerSubject.State or CompTick is already owned by another local patch.");
            return;
        }

        harmony.Patch(stateGetter,
            prefix: new HarmonyMethod(typeof(OverseerStateOptimization), nameof(StatePrefix)),
            postfix: new HarmonyMethod(typeof(OverseerStateOptimization), nameof(StatePostfix)) { priority = Priority.First });
        harmony.Patch(compTick,
            prefix: new HarmonyMethod(typeof(OverseerStateOptimization), nameof(TickPrefix)));
        Diagnostics.SetAdvancedStatus(Def.Key,
            "Installed; State cached until the relations or controlled lists change, no-op CompTick skipped.");

        FishCacheGc.Register(purger);
    }

    private static void Reset()
    {
        cache.Clear();
    }

    private static bool SettingsOn =>
        PortablePerformanceMod.Settings != null && PortablePerformanceMod.Settings.GetAdvanced(Def.Key, Def.DefaultOn);

    private static bool CanUse => Scribe.mode == LoadSaveMode.Inactive && UnityData.IsInMainThread;

    private static bool GuardAllows()
    {
        string reason = null;
        if (compatibility != null && compatibility.Allows(out reason))
            return true;
        var status = "Off: " + (reason ?? "Overseer compatibility check could not complete.");
        if (!Diagnostics.AdvancedStatus.TryGetValue(Def.Key, out var current) || current != status)
            Diagnostics.SetAdvancedStatus(Def.Key, status);
        return false;
    }

    /// <summary>
    /// Like Compat.HasForeignOwners, but foreign postfixes on State are fine (our postfix runs first with
    /// Priority.First), unless they ask whether the original ran (__runOriginal).
    /// L7.5b/4.2: whitelist local; su centralizacion en PatchRegistry/Compat queda para L10 (no mover todavia).
    /// </summary>
    private static bool HasBlockingForeignOwners(MethodBase method, out string reason)
    {
        var info = Harmony.GetPatchInfo(method);
        if (info == null)
        {
            reason = null;
            return false;
        }

        var blocking = new List<string>();
        foreach (var patch in info.Prefixes.Concat(info.Transpilers).Concat(info.Finalizers))
        {
            if (patch.owner != "PortablePerformance.Main")
                blocking.Add(patch.owner);
        }
        foreach (var patch in info.Postfixes)
        {
            if (patch.owner != "PortablePerformance.Main"
                && patch.PatchMethod != null
                && patch.PatchMethod.GetParameters().Any(parameter => parameter.Name == "__runOriginal"))
            {
                blocking.Add(patch.owner);
            }
        }

        reason = blocking.Count == 0 ? null : string.Join(", ", blocking.Distinct());
        return blocking.Count > 0;
    }

    private static bool TryGetValid(CompOverseerSubject comp, out OverseerSubjectState state)
    {
        state = default;
        if (!cache.TryGetValue(comp, out var e))
            return false;
        var relations = (comp.parent as Pawn)?.relations;
        if (relations == null)
            return false;
        var list = relations.DirectRelations;
        if (list != e.Relations || Stamps.Version(list) != e.RelationsVersion)
            return false;
        var tracker = e.Overseer?.mechanitor;
        if (tracker != e.Tracker)
            return false;
        if (tracker != null)
        {
            var controlled = tracker.ControlledPawns;
            if (controlled != e.Controlled || Stamps.Version(controlled) != e.ControlledVersion)
                return false;
        }
        state = e.State;
        return true;
    }

    private static void Record(CompOverseerSubject comp, OverseerSubjectState state)
    {
        var relations = (comp.parent as Pawn)?.relations;
        if (relations == null)
            return;
        var list = relations.DirectRelations;
        var overseer = relations.GetFirstDirectRelationPawn(PawnRelationDefOf.Overseer);
        var tracker = overseer?.mechanitor;
        var controlled = tracker?.ControlledPawns;
        if (list == null || (tracker != null && controlled == null))
            return;
        cache[comp] = new Entry
        {
            Relations = list,
            RelationsVersion = Stamps.Version(list),
            Overseer = overseer,
            Tracker = tracker,
            Controlled = controlled,
            ControlledVersion = controlled == null ? 0 : Stamps.Version(controlled),
            State = state,
        };
    }

    private static bool StatePrefix(CompOverseerSubject __instance, ref OverseerSubjectState __result, out bool __state)
    {
        __state = false;
        if (!SettingsOn || !CanUse)
            return true;
        if (!GuardAllows())
            return true;
        if (TryGetValid(__instance, out var cached))
        {
            __result = cached;
            return false;
        }
        __state = true;
        return true;
    }

    private static void StatePostfix(CompOverseerSubject __instance, OverseerSubjectState __result, bool __state)
    {
        if (!__state)
            return;
        Record(__instance, __result);
    }

    /// <summary>
    /// True when vanilla CompTick is known to do nothing: no effecter to clean up or tick, and CanGoFeral is
    /// false because the mech is not spawned, has no overseer subject, or is overseen.
    /// </summary>
    private static bool NoOp(CompOverseerSubject comp)
    {
        if (effect == null || debugDisableField == null || (bool)debugDisableField.GetValue(null) || effect(comp) != null || !(comp.parent is Pawn pawn))
            return false;
        if (!pawn.Spawned)
            return true;
        var subject = pawn.OverseerSubject;
        if (subject == null)
            return true;
        return TryGetValid(subject, out var state) && state == OverseerSubjectState.Overseen;
    }

    private static bool TickPrefix(CompOverseerSubject __instance)
    {
        if (!SettingsOn || !CanUse)
            return true;
        if (!GuardAllows())
            return true;
        return !NoOp(__instance);
    }
}
