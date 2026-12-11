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
/// After ticking a thing that holds other things, Thing.DoTick walks its contents: it checks whether the holder
/// is suspended (a walk up the holder chain to the world, with a world-object lookup), collects the child
/// holders, and calls DoTick on every contained thing. Every pawn does this each tick for its apparel,
/// equipment, inventory and carried thing, and so does every construction frame and bookcase. Almost all
/// contained things do nothing when ticked this way: apparel, weapons and resources never tick, books tick
/// rarely (every 250 ticks by their hash).
///
/// For pawns, frames and bookcases (exact types), this checks the contents first and skips the walk when every
/// thing it would tick does nothing this tick: not destroyed, not spawned, held by that owner, not itself a
/// holder, and a Never ticker, or a Rare/Long ticker not on its 250/2000-tick hash. Frames and bookcases also
/// need no holder comps on their items (those would be ticked as child holders). Otherwise vanilla runs. Exact.
/// </summary>
internal sealed class ContentsTickSkipOptimization : IAdvancedOptimization
{
    public OptimizationDef GetDef() => Def;

    internal static readonly OptimizationDef Def = new OptimizationDef
    {
        Key = "contentsskip",
        Label = "Skip idle contents ticking  (exact)",
        Description = "Pawns' clothes, weapons and inventory, and construction sites' materials, are checked every tick in " +
                      "case they need ticking. When none of them do anything this tick, the check is skipped.",
        DefaultOn = true,
        Install = Install,
        Reset = Reset,
    };

    private const string Owner = nameof(ContentsTickSkipOptimization);

    // Resolved and type-checked in Install; null until a valid 1.7 shape is confirmed.
    private static AccessTools.FieldRef<ThingOwner, bool> dontTickContents;
    private static bool[] alwaysTicks; // by ThingDef.index: Normal ticker, or a holder type (ticked as a child holder)
    private static CompatibilityGuard compatibility;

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

        var doTick = ExactMethod(typeof(Thing), nameof(Thing.DoTick), typeof(void), false);
        var contentsSuspended = ExactMethod(typeof(ThingOwnerUtility), nameof(ThingOwnerUtility.ContentsSuspended),
            typeof(bool), true, typeof(IThingHolder));

        var guarded = new MethodBase[]
        {
            doTick,
            AccessTools.Method(typeof(ThingOwner), nameof(ThingOwner.DoTick)),
            AccessTools.Method(typeof(Pawn), nameof(Pawn.GetChildHolders)),
            AccessTools.Method(typeof(Frame), nameof(Frame.GetChildHolders)),
            AccessTools.Method(typeof(Building_Bookcase), nameof(Building_Bookcase.GetChildHolders)),
            AccessTools.Method(typeof(Pawn), nameof(Pawn.GetDirectlyHeldThings)),
            AccessTools.Method(typeof(Frame), nameof(Frame.GetDirectlyHeldThings)),
            AccessTools.Method(typeof(Building_Bookcase), nameof(Building_Bookcase.GetDirectlyHeldThings)),
            AccessTools.Method(typeof(Pawn_InventoryTracker), nameof(Pawn_InventoryTracker.GetDirectlyHeldThings)),
            AccessTools.Method(typeof(Pawn_CarryTracker), nameof(Pawn_CarryTracker.GetDirectlyHeldThings)),
            AccessTools.Method(typeof(Pawn_EquipmentTracker), nameof(Pawn_EquipmentTracker.GetDirectlyHeldThings)),
            AccessTools.Method(typeof(Pawn_ApparelTracker), nameof(Pawn_ApparelTracker.GetDirectlyHeldThings)),
            AccessTools.Method(typeof(ThingOwnerUtility), nameof(ThingOwnerUtility.AppendThingHoldersFromThings)),
        };

        var dontTickContentsField = AccessTools.Field(typeof(ThingOwner), "dontTickContents");
        if (doTick == null || contentsSuspended == null
            || guarded.Any(method => method == null)
            || dontTickContentsField == null || dontTickContentsField.FieldType != typeof(bool)
            || dontTickContentsField.IsStatic)
        {
            MarkOff("Thing.DoTick, ThingOwnerUtility.ContentsSuspended, ThingOwner.dontTickContents or a guarded "
                + "contents method did not resolve to the exact 1.7 signature.");
            return;
        }

        foreach (var method in guarded)
        {
            if (Compat.HasForeignOwners(method, out var owners))
            {
                MarkOff($"{method.DeclaringType?.Name}.{method.Name} is patched by {owners}");
                return;
            }
        }

        if (Compat.HasForeignOwners(contentsSuspended, out var suspendedOwners))
        {
            MarkOff($"ThingOwnerUtility.ContentsSuspended is patched by {suspendedOwners}");
            return;
        }

        if (!PatchRegistry.TryClaim(doTick, Owner))
        {
            MarkOff("Thing.DoTick is owned by another local patch.");
            return;
        }

        dontTickContents = AccessTools.FieldRefAccess<ThingOwner, bool>("dontTickContents");
        compatibility = Compat.GetGuard(Owner,
            guarded.Concat(new MethodBase[] { contentsSuspended }).ToArray());
        alwaysTicks = null;

        harmony.Patch(doTick,
            transpiler: new HarmonyMethod(typeof(ContentsTickSkipOptimization), nameof(Transpiler)));

        Diagnostics.SetAdvancedStatus(Def.Key, "Installed; exact idle-contents skip in Thing.DoTick.");
    }

    private static void Reset()
    {
        alwaysTicks = null;
        compatibility = null;
        dontTickContents = null;

        var settings = PortablePerformanceMod.Settings;
        Diagnostics.SetAdvancedStatus(
            Def.Key,
            settings != null && settings.GetAdvanced(Def.Key, Def.DefaultOn)
                ? "Off: not installed."
                : "Disabled in settings.");
    }

    public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var target = AccessTools.Method(typeof(ThingOwnerUtility), nameof(ThingOwnerUtility.ContentsSuspended));
        if (target == null)
            return new List<CodeInstruction>(instructions);
        return TranspilerUtil.Replace(instructions, 1, "Idle-contents skipping (ContentsSuspended in Thing.DoTick)",
            ins => ins.Calls(target),
            ins =>
            {
                ins.operand = AccessTools.Method(typeof(ContentsTickSkipOptimization), nameof(SkipContents));
                return new[] { ins };
            });
    }

    private static void BuildTable()
    {
        var defs = DefDatabase<ThingDef>.AllDefsListForReading;
        // L7.5a/A2: with no defs loaded, leave alwaysTicks null so the next call retries
        // instead of pinning an empty table (permanent fallback).
        if (defs.Count == 0)
            return;
        alwaysTicks = new bool[defs.Max(d => d.index) + 1];
        foreach (var d in defs)
            alwaysTicks[d.index] = d.tickerType == TickerType.Normal || d.thingClass != null && typeof(IThingHolder).IsAssignableFrom(d.thingClass);
    }

    /// <summary>Replaces ContentsSuspended(holder) in Thing.DoTick; true makes DoTick return before the contents walk.</summary>
    public static bool SkipContents(IThingHolder holder)
    {
        if (!Use || dontTickContents == null || holder == null || Current.ProgramState != ProgramState.Playing)
            return ThingOwnerUtility.ContentsSuspended(holder);
        if (alwaysTicks == null)
            BuildTable();
        if (alwaysTicks == null)
            return ThingOwnerUtility.ContentsSuspended(holder);
        var now = Find.TickManager.TicksGame;
        bool inert;
        var type = holder.GetType();
        if (type == typeof(Pawn))
        {
            var p = (Pawn)holder;
            // Pawn.GetChildHolders: its own (null) container, then inventory, carryTracker, equipment, apparel.
            inert = Inert(p.apparel?.GetDirectlyHeldThings(), now, false) && Inert(p.equipment?.GetDirectlyHeldThings(), now, false) &&
                    Inert(p.carryTracker?.innerContainer, now, false) && Inert(p.inventory?.innerContainer, now, false);
        }
        else if (type == typeof(Frame))
        {
            inert = Inert(((Frame)holder).resourceContainer, now, true);
        }
        else if (type == typeof(Building_Bookcase))
        {
            inert = Inert(holder.GetDirectlyHeldThings(), now, true);
        }
        else
            return ThingOwnerUtility.ContentsSuspended(holder);

        if (!inert)
            return ThingOwnerUtility.ContentsSuspended(holder);
        return true;
    }

    /// <summary>
    /// True when ThingOwner.DoTick on this owner does nothing this tick. checkComps: the owner's holder uses
    /// AppendThingHoldersFromThings, which also ticks holder comps of its items.
    /// </summary>
    private static bool Inert(ThingOwner owner, int now, bool checkComps)
    {
        if (owner == null || dontTickContents(owner))
            return true;
        for (var i = owner.Count - 1; i >= 0; i--)
        {
            var t = owner[i];
            var def = t.def;
            if (def.index >= alwaysTicks.Length || alwaysTicks[def.index] || t.Destroyed || t.Spawned || t.holdingOwner != owner || t is IThingHolder)
                return Fallback(def);
            switch (def.tickerType)
            {
                case TickerType.Never:
                    break;
                case TickerType.Rare:
                    if (unchecked(now + Gen.HashOffset(t)) % 250 == 0)
                        return false;
                    break;
                case TickerType.Long:
                    if (unchecked(now + Gen.HashOffset(t)) % 2000 == 0)
                        return false;
                    break;
                default:
                    return Fallback(def);
            }
            if (checkComps && t is ThingWithComps twc)
            {
                var comps = twc.AllComps;
                for (var c = 0; c < comps.Count; c++)
                    if (comps[c] is IThingHolder)
                        return Fallback(def);
            }
        }
        return true;
    }

    private static bool Fallback(ThingDef def) => false;
}
