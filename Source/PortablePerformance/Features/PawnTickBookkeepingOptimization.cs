// Adapted from Free Performance (MIT, Brage Evjen) for RimWorld 1.7.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace PortablePerformance;

/// <summary>
/// Pawn.Tick, Pawn.TickInterval and (every frame) Pawn.ProcessPostTickVisuals do some bookkeeping for every pawn,
/// every time, that has a fixed answer for pawns standing on a map:
/// - Suspended and IsWorldPawn look the pawn up in the world-pawn sets (3 hash lookups each). A spawned pawn is
///   never a world pawn: Pawn.SpawnSetup removes it from WorldPawns and WorldPawns.PassToWorld refuses spawned
///   pawns. So for a spawned pawn of the plain Pawn type both are false.
/// - BloodRainTick asks whether the pawn is exposed to blood rain; without an active blood-rain condition on the
///   map it cannot be (checked once per map per tick).
/// - GeneTrackerTick calls Active and Tick on every gene; Gene.Tick is empty and no gene type overrides it, so
///   the loop does nothing. Skipped only if no loaded gene type overrides Tick or Active.
/// Exact.
/// </summary>
internal sealed class PawnTickBookkeepingOptimization : IAdvancedOptimization
{
    public OptimizationDef GetDef() => Def;

    internal static readonly OptimizationDef Def = new OptimizationDef
    {
        Key = "pawnbook",
        Label = "Faster pawn bookkeeping  (exact)",
        Description = "Skips per-tick lookups whose answer is fixed for pawns on a map (\"is this a world pawn?\", " +
                      "\"is there blood rain?\") and the gene tick loop, which does nothing. Same result.",
        DefaultOn = true,
        Install = Install,
        Reset = Reset,
    };

    private const string Owner = nameof(PawnTickBookkeepingOptimization);

    private static bool genesSkippable;
    private static long suspendedHits, worldPawnHits, bloodRainSkips, geneSkips;
    private static CompatibilityGuard compatibility;

    // Blood-rain presence per map per tick (Free Performance's BloodRainCache): ExposedToBloodRain needs a
    // GameCondition_BloodRain that has run for more than 2000 ticks, so a condition started later in the same
    // tick cannot change the answer, and a removed one only makes the real check run once more.
    private static Map bloodRainMap;
    private static int bloodRainTick = -1;
    private static bool bloodRainPresent;

    private static bool EnabledOnMainThread()
    {
        var settings = PortablePerformanceMod.Settings;
        return settings != null
            && settings.GetAdvanced(Def.Key, Def.DefaultOn)
            && UnityData.IsInMainThread;
    }

    private static void MarkOff(string reason)
    {
        var status = "Off: " + reason;
        if (!Diagnostics.AdvancedStatus.TryGetValue(Def.Key, out var current) || current != status)
            Diagnostics.SetAdvancedStatus(Def.Key, status);
    }

    private static bool GuardAllows()
    {
        var guard = compatibility;
        if (guard == null)
            return false;
        if (guard.Allows(out var reason))
            return true;
        MarkOff(reason ?? "The compatibility guard could not complete.");
        return false;
    }

    private static bool Use => EnabledOnMainThread() && GuardAllows();

    private static bool IsExact(
        MethodInfo method, Type returnType, bool isStatic, params Type[] parameterTypes)
    {
        if (method == null || method.IsStatic != isStatic || method.ReturnType != returnType)
            return false;

        var parameters = method.GetParameters();
        if (parameters.Length != parameterTypes.Length)
            return false;

        for (var i = 0; i < parameters.Length; i++)
        {
            if (parameters[i].ParameterType != parameterTypes[i])
                return false;
        }

        return true;
    }

    private static MethodInfo ExactMethod(
        Type type, string name, Type returnType, bool isStatic, params Type[] parameterTypes)
    {
        var method = AccessTools.Method(type, name, parameterTypes);
        if (method == null || method.DeclaringType != type
            || !IsExact(method, returnType, isStatic, parameterTypes))
            return null;

        return method;
    }

    private static MethodInfo ExactGetter(Type type, string propertyName, Type returnType)
    {
        var getter = AccessTools.PropertyGetter(type, propertyName);
        if (getter == null || getter.IsStatic || getter.ReturnType != returnType
            || getter.GetParameters().Length != 0)
            return null;

        return getter;
    }

    private static void Install(Harmony harmony)
    {
        var settings = PortablePerformanceMod.Settings;
        if (settings == null)
            return;
        if (!settings.GetAdvanced(Def.Key, Def.DefaultOn))
        {
            Diagnostics.SetAdvancedStatus(Def.Key, "Disabled in settings.");
            return;
        }

        var tick = ExactMethod(typeof(Pawn), "Tick", typeof(void), false);
        var tickInterval = ExactMethod(typeof(Pawn), "TickInterval", typeof(void), false, typeof(int));
        var postTickVisuals = ExactMethod(typeof(Pawn), nameof(Pawn.ProcessPostTickVisuals), typeof(void), false);

        // Stays off if another mod patches the methods whose answers are assumed.
        var guarded = new MethodBase[]
        {
            ExactGetter(typeof(Pawn), nameof(Pawn.Suspended), typeof(bool)),
            ExactGetter(typeof(Thing), nameof(Thing.Suspended), typeof(bool)),
            ExactMethod(typeof(WorldPawnsUtility), nameof(WorldPawnsUtility.IsWorldPawn), typeof(bool), true, typeof(Pawn)),
            ExactMethod(typeof(WorldPawns), nameof(WorldPawns.Contains), typeof(bool), false, typeof(Pawn)),
            ExactMethod(typeof(WorldPawns), nameof(WorldPawns.GetSituation), typeof(WorldPawnSituation), false, typeof(Pawn)),
            ExactMethod(typeof(BloodRainUtility), nameof(BloodRainUtility.BloodRainTick), typeof(void), true, typeof(Pawn)),
            ExactMethod(typeof(BloodRainUtility), nameof(BloodRainUtility.ExposedToBloodRain), typeof(bool), true, typeof(Pawn)),
            ExactMethod(typeof(Pawn_GeneTracker), nameof(Pawn_GeneTracker.GeneTrackerTick), typeof(void), false),
            ExactMethod(typeof(Gene), nameof(Gene.Tick), typeof(void), false),
            ExactGetter(typeof(Gene), nameof(Gene.Active), typeof(bool)),
        };

        if (tick == null || tickInterval == null || postTickVisuals == null
            || guarded.Any(method => method == null))
        {
            MarkOff("Pawn.Tick, Pawn.TickInterval, Pawn.ProcessPostTickVisuals or a guarded bookkeeping "
                + "method did not resolve to the exact 1.7 signature.");
            return;
        }

        foreach (var method in new MethodBase[] { tick, tickInterval, postTickVisuals }.Concat(guarded))
        {
            if (Compat.HasForeignOwners(method, out var owners))
            {
                MarkOff($"{method.DeclaringType?.Name}.{method.Name} is patched by {owners}");
                return;
            }
        }

        if (!PatchRegistry.TryClaim(tick, Owner)
            || !PatchRegistry.TryClaim(tickInterval, Owner)
            || !PatchRegistry.TryClaim(postTickVisuals, Owner))
        {
            MarkOff("Pawn.Tick, Pawn.TickInterval or Pawn.ProcessPostTickVisuals is owned by another local patch.");
            return;
        }

        genesSkippable = GenTypes.AllSubclasses(typeof(Gene)).All(t =>
            AccessTools.Method(t, nameof(Gene.Tick))?.DeclaringType == typeof(Gene) &&
            (AccessTools.PropertyGetter(t, nameof(Gene.Active))?.DeclaringType == typeof(Gene) ||
             AccessTools.PropertyGetter(t, nameof(Gene.Active))?.DeclaringType == typeof(Gene_ChemicalDependency)));

        compatibility = Compat.GetGuard(Owner,
            new MethodBase[] { tick, tickInterval, postTickVisuals }.Concat(guarded).ToArray());

        var transpiler = new HarmonyMethod(typeof(PawnTickBookkeepingOptimization), nameof(Transpiler));
        harmony.Patch(tick, transpiler: transpiler);
        harmony.Patch(tickInterval, transpiler: transpiler);
        // Every frame, for every spawned pawn (visual updates after ticking): the same Suspended lookup.
        harmony.Patch(postTickVisuals, transpiler: transpiler);

        Diagnostics.SetAdvancedStatus(Def.Key,
            "Installed; exact bookkeeping shortcuts in Pawn.Tick/TickInterval/ProcessPostTickVisuals.");
    }

    private static void Reset()
    {
        suspendedHits = worldPawnHits = bloodRainSkips = geneSkips = 0;
        bloodRainMap = null;
        bloodRainTick = -1;
        compatibility = null;

        var settings = PortablePerformanceMod.Settings;
        Diagnostics.SetAdvancedStatus(
            Def.Key,
            settings != null && settings.GetAdvanced(Def.Key, Def.DefaultOn)
                ? "Off: not installed."
                : "Disabled in settings.");
    }

    public static IEnumerable<CodeInstruction> Transpiler(
        IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
    {
        var suspended = AccessTools.PropertyGetter(typeof(Thing), nameof(Thing.Suspended));
        var isWorldPawn = AccessTools.Method(typeof(WorldPawnsUtility), nameof(WorldPawnsUtility.IsWorldPawn));
        var bloodRain = AccessTools.Method(typeof(BloodRainUtility), nameof(BloodRainUtility.BloodRainTick));
        var geneTick = AccessTools.Method(typeof(Pawn_GeneTracker), nameof(Pawn_GeneTracker.GeneTrackerTick));
        if (suspended == null || isWorldPawn == null || bloodRain == null || geneTick == null)
            return new List<CodeInstruction>(instructions);

        string Helper(CodeInstruction ins) =>
            ins.Calls(suspended) ? nameof(FastSuspended) :
            ins.Calls(isWorldPawn) ? nameof(FastIsWorldPawn) :
            ins.Calls(bloodRain) ? nameof(FastBloodRainTick) :
            ins.Calls(geneTick) ? nameof(FastGeneTrackerTick) : null;
        var expected = __originalMethod.Name == "Tick" ? 5
            : __originalMethod.Name == "TickInterval" ? 2 : 1;
        return TranspilerUtil.Replace(instructions, expected,
            $"Pawn bookkeeping shortcut (Pawn.{__originalMethod.Name})",
            ins => Helper(ins) != null,
            ins =>
            {
                var name = Helper(ins);
                ins.opcode = OpCodes.Call;
                ins.operand = AccessTools.Method(typeof(PawnTickBookkeepingOptimization), name);
                return new[] { ins };
            });
    }

    private static bool BloodRainPossible(Map m)
    {
        if (m == null)
            return true;
        var now = Find.TickManager.TicksGame;
        if (m != bloodRainMap || now != bloodRainTick)
        {
            bloodRainMap = m;
            bloodRainTick = now;
            bloodRainPresent = m.gameConditionManager.GetActiveCondition<GameCondition_BloodRain>() != null;
        }
        return bloodRainPresent;
    }

    public static bool FastSuspended(Thing t)
    {
        if (!Use || !(t is Pawn p) || p.GetType() != typeof(Pawn) || !p.Spawned)
            return t.Suspended;
        suspendedHits++;
        return false;
    }

    public static bool FastIsWorldPawn(Pawn p)
    {
        if (!Use || !p.Spawned)
            return WorldPawnsUtility.IsWorldPawn(p);
        worldPawnHits++;
        return false;
    }

    public static void FastBloodRainTick(Pawn p)
    {
        if (!Use || !ModsConfig.AnomalyActive || BloodRainPossible(p.MapHeld))
        {
            BloodRainUtility.BloodRainTick(p);
            return;
        }
        bloodRainSkips++;
    }

    public static void FastGeneTrackerTick(Pawn_GeneTracker genes)
    {
        if (!Use || !genesSkippable)
        {
            genes.GeneTrackerTick();
            return;
        }
        geneSkips++;
    }
}
