// Adapted from Free Performance (MIT, Brage Evjen) for RimWorld 1.7.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace PortablePerformance;

/// <summary>
/// ThoughtWorker_MusicalInstrumentListeningBase.CurrentStateInternal runs a reachable-closest-thing search for an
/// instrument of its def within range whose validator requires IsBeingPlayed, on every mood recalculation of every
/// colonist (~0.6 searches per tick in the benchmark save). When no instrument of that def on the map is being
/// played, that search cannot find anything and the result is inactive. Checking the handful of instruments of the
/// def first gives the same answer without the search. Exact.
/// </summary>
internal sealed class MusicListeningOptimization : IAdvancedOptimization
{
    public OptimizationDef GetDef() => Def;

    internal static readonly OptimizationDef Def = new OptimizationDef
    {
        Key = "musiccheck",
        Label = "Skip the 'listening to music' search when nobody is playing  (exact)",
        Description = "Every mood recalculation searched the map for a nearby instrument being played. If no instrument " +
                      "of that kind is being played anywhere on the map, the answer is known without searching.",
        DefaultOn = true,
        Install = Install,
        Reset = Reset,
    };

    private const string Owner = "MusicListeningOptimization";

    // Virtual call, so subclasses' InstrumentDef overrides are used.
    private static Func<ThoughtWorker_MusicalInstrumentListeningBase, ThingDef> instrumentDef;
    private static CompatibilityGuard compatibility;

    private static void Install(Harmony harmony)
    {
        var target = AccessTools.Method(
            typeof(ThoughtWorker_MusicalInstrumentListeningBase),
            "CurrentStateInternal",
            new[] { typeof(Pawn) });
        var instrumentDefGetter = AccessTools.PropertyGetter(
            typeof(ThoughtWorker_MusicalInstrumentListeningBase),
            "InstrumentDef");
        var instrumentDefMethod = instrumentDefGetter as MethodInfo;
        if (!(target is MethodInfo targetMethod)
            || targetMethod.ReturnType != typeof(ThoughtState)
            || targetMethod.IsStatic
            || targetMethod.DeclaringType != typeof(ThoughtWorker_MusicalInstrumentListeningBase)
            || !targetMethod.GetParameters().Select(parameter => parameter.ParameterType).SequenceEqual(new[] { typeof(Pawn) })
            || instrumentDefMethod == null
            || instrumentDefMethod.ReturnType != typeof(ThingDef)
            || instrumentDefMethod.GetParameters().Length != 0)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: ThoughtWorker_MusicalInstrumentListeningBase.CurrentStateInternal(Pawn) or InstrumentDef did not match the exact expected signature.");
            return;
        }

        var guarded = new List<MethodBase> { target, instrumentDefGetter };
        foreach (var subclass in typeof(ThoughtWorker_MusicalInstrumentListeningBase).AllSubclasses())
        {
            var subclassMethod = AccessTools.DeclaredMethod(subclass, "CurrentStateInternal");
            if (subclassMethod != null)
                guarded.Add(subclassMethod);
        }

        foreach (var method in guarded)
        {
            if (Compat.HasForeignOwners(method, out var reason))
            {
                Diagnostics.SetAdvancedStatus(Def.Key,
                    $"Off: {method.DeclaringType?.Name}.{method.Name} is patched by {reason}.");
                return;
            }
        }

        try
        {
            instrumentDef = AccessTools.MethodDelegate<Func<ThoughtWorker_MusicalInstrumentListeningBase, ThingDef>>(instrumentDefMethod);
        }
        catch (Exception)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: ThoughtWorker_MusicalInstrumentListeningBase.InstrumentDef could not be turned into a delegate.");
            return;
        }

        compatibility = Compat.GetGuard(Owner, guarded.ToArray());
        if (!PatchRegistry.TryClaim(target, Owner))
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: ThoughtWorker_MusicalInstrumentListeningBase.CurrentStateInternal is already owned by another local patch.");
            return;
        }

        harmony.Patch(target,
            prefix: new HarmonyMethod(typeof(MusicListeningOptimization), nameof(Prefix)));
        Diagnostics.SetAdvancedStatus(Def.Key,
            "Installed; inactive without searching when no instrument of the def on the map is being played.");
    }

    private static void Reset()
    {
        // No cache: the shortcut only reads the map's current instruments.
    }

    /// <summary>True when no instrument of the worker's def on the pawn's map is being played.</summary>
    private static bool NobodyPlaying(ThoughtWorker_MusicalInstrumentListeningBase worker, Pawn p)
    {
        if (instrumentDef == null)
            return false;
        var def = instrumentDef(worker);
        if (def == null)
            return false;
        foreach (var t in p.Map.listerThings.ThingsOfDef(def))
            if (t is Building_MusicalInstrument instrument && instrument.IsBeingPlayed)
                return false;
        return true;
    }

    private static bool Prefix(ThoughtWorker_MusicalInstrumentListeningBase __instance, Pawn p, ref ThoughtState __result)
    {
        var settings = PortablePerformanceMod.Settings;
        if (settings == null || !settings.GetAdvanced(Def.Key, Def.DefaultOn) || p?.Map == null || !UnityData.IsInMainThread)
            return true;

        string reason = null;
        if (compatibility == null || !compatibility.Allows(out reason))
        {
            var status = "Off: " + (reason ?? "Music listening compatibility check could not complete.");
            if (!Diagnostics.AdvancedStatus.TryGetValue(Def.Key, out var current) || current != status)
                Diagnostics.SetAdvancedStatus(Def.Key, status);
            return true;
        }

        if (!NobodyPlaying(__instance, p))
            return true;

        __result = ThoughtState.Inactive;
        return false;
    }
}
