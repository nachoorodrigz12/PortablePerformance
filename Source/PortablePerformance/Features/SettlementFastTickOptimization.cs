// Adapted from Free Performance (MIT, Brage Evjen) for RimWorld 1.7.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld.Planet;
using Verse;

namespace PortablePerformance;

/// <summary>
/// Every world object is ticked every tick, and a late game has hundreds of settlements (250 on the test save).
/// WorldObject.DoTick for a settlement calls Tick (a loop over its comps, whose CompTick is WorldObjectComp's empty
/// one), counts tickDelta, runs TickInterval on its 15-tick interval, and walks its contents: its own things
/// (MapParent: none), its map (skipped by DoTick, owner is the Map) and its trader's stock.
///
/// On a tick that is not the settlement's interval tick, with only empty-CompTick comps and no trade stock, all of
/// that does nothing except tickDelta++; this does exactly that. Interval ticks, settlements with stock or other
/// comps, and every other world object type run vanilla. Exact.
/// </summary>
internal sealed class SettlementFastTickOptimization : IAdvancedOptimization
{
    public OptimizationDef GetDef() => Def;

    internal static readonly OptimizationDef Def = new OptimizationDef
    {
        Key = "settlementtick",
        Label = "Skip idle settlement ticks  (exact)",
        Description = "Hundreds of world-map settlements are ticked every tick even though almost all of them have " +
                      "nothing to do between their regular 15-tick updates. Those empty ticks are skipped.",
        DefaultOn = true,
        Install = Install,
        Reset = Reset,
    };

    private const string Owner = nameof(SettlementFastTickOptimization);

    private sealed class CompsState
    {
        public List<WorldObjectComp> List;
        public int Count;
        public bool Idle;
    }

    // L7.5a/A6: weak keys — a strong Dictionary<WorldObject, CompsState> retained
    // dead world objects (and their maps) forever.
    private static ConditionalWeakTable<WorldObject, CompsState> comps = new ConditionalWeakTable<WorldObject, CompsState>();
    private static readonly Dictionary<Type, bool> emptyCompTick = new Dictionary<Type, bool>();

    // Resolved and type-checked in Install; null until a valid 1.7 shape is confirmed.
    private static AccessTools.FieldRef<WorldObject, int> tickDelta;
    private static AccessTools.FieldRef<WorldObject, List<WorldObjectComp>> objectComps;
    private static MethodBase[] guardMethods;

    private static bool guardChecked, guardBlocked;

    private static bool Enabled()
    {
        var settings = PortablePerformanceMod.Settings;
        return settings != null && settings.GetAdvanced(Def.Key, Def.DefaultOn);
    }

    private static void Off(string reason)
    {
        Diagnostics.SetAdvancedStatus(Def.Key, "Off: " + reason);
    }

    private static void Install(Harmony harmony)
    {
        if (!Enabled())
        {
            Diagnostics.SetAdvancedStatus(Def.Key, "Disabled in settings.");
            return;
        }

        var doTick = AccessTools.Method(typeof(WorldObject), nameof(WorldObject.DoTick));
        if (doTick == null || doTick.ReturnType != typeof(void) || doTick.GetParameters().Length != 0)
        {
            Off("WorldObject.DoTick did not resolve to the exact void DoTick() signature.");
            return;
        }

        var tickDeltaField = AccessTools.Field(typeof(WorldObject), "tickDelta");
        var compsField = AccessTools.Field(typeof(WorldObject), "comps");
        if (tickDeltaField == null || tickDeltaField.FieldType != typeof(int)
            || compsField == null || compsField.FieldType != typeof(List<WorldObjectComp>))
        {
            Off("WorldObject tickDelta/comps fields did not match the exact 1.7 types.");
            return;
        }

        var methods = new MethodBase[]
        {
            doTick,
            AccessTools.Method(typeof(WorldObject), "Tick"),
            AccessTools.Method(typeof(WorldObject), "TickInterval"),
            AccessTools.Method(typeof(WorldObjectComp), nameof(WorldObjectComp.CompTick)),
            AccessTools.PropertyGetter(typeof(WorldObject), "UpdateRateTicks"),
            AccessTools.PropertyGetter(typeof(WorldObject), "UpdateRateTickOffset"),
            AccessTools.Method(typeof(Settlement), nameof(Settlement.GetChildHolders)),
            AccessTools.Method(typeof(MapParent), nameof(MapParent.GetChildHolders)),
            AccessTools.Method(typeof(MapParent), nameof(MapParent.GetDirectlyHeldThings)),
            AccessTools.Method(typeof(Settlement_TraderTracker), nameof(Settlement_TraderTracker.GetDirectlyHeldThings)),
            AccessTools.Method(typeof(ThingOwner), nameof(ThingOwner.DoTick)),
            AccessTools.PropertyGetter(typeof(WorldRendererUtility), nameof(WorldRendererUtility.WorldSelected)),
        };
        if (methods.Any(method => method == null))
        {
            Off("A guard method used by the settlement fast tick did not resolve.");
            return;
        }

        if (AccessTools.Method(typeof(Settlement), "Tick")?.DeclaringType != typeof(WorldObject) ||
            AccessTools.PropertyGetter(typeof(Settlement), "UpdateRateTicks")?.DeclaringType != typeof(WorldObject) ||
            AccessTools.PropertyGetter(typeof(Settlement), "UpdateRateTickOffset")?.DeclaringType != typeof(WorldObject))
        {
            Off("Settlement overrides Tick or its update-rate properties; the exact fast path does not apply.");
            return;
        }

        if (Compat.HasForeignOwners(doTick, out var reason))
        {
            Off($"WorldObject.DoTick is patched by {reason}");
            return;
        }

        if (!PatchRegistry.TryClaim(doTick, Owner))
        {
            Off("WorldObject.DoTick is owned by another Portable Performance patch.");
            return;
        }

        tickDelta = AccessTools.FieldRefAccess<WorldObject, int>("tickDelta");
        objectComps = AccessTools.FieldRefAccess<WorldObject, List<WorldObjectComp>>("comps");
        guardMethods = methods;
        guardChecked = false;
        guardBlocked = false;

        harmony.Patch(doTick,
            prefix: new HarmonyMethod(typeof(SettlementFastTickOptimization), nameof(Prefix)) { priority = Priority.First });

        Diagnostics.SetAdvancedStatus(Def.Key, "Installed; idle settlement ticks skipped exactly.");
    }

    private static void Reset()
    {
        comps = new ConditionalWeakTable<WorldObject, CompsState>();
        emptyCompTick.Clear();
        guardChecked = false;
        guardBlocked = false;
    }

    private static bool Blocked()
    {
        if (guardChecked)
            return guardBlocked;
        guardChecked = true;
        if (guardMethods == null)
        {
            guardBlocked = true;
            return guardBlocked;
        }
        foreach (var m in guardMethods)
        {
            if (Compat.HasForeignOwners(m, out var owners))
            {
                Off($"{m.DeclaringType?.Name}.{m.Name} is patched by {owners}");
                guardBlocked = true;
            }
        }
        if (AccessTools.Method(typeof(Settlement), "Tick")?.DeclaringType != typeof(WorldObject) ||
            AccessTools.PropertyGetter(typeof(Settlement), "UpdateRateTicks")?.DeclaringType != typeof(WorldObject) ||
            AccessTools.PropertyGetter(typeof(Settlement), "UpdateRateTickOffset")?.DeclaringType != typeof(WorldObject))
            guardBlocked = true;
        return guardBlocked;
    }

    private static bool CompsIdle(WorldObject wo)
    {
        var list = objectComps(wo);
        if (list == null)
            return true;
        var c = comps.GetValue(wo, static _ => new CompsState());
        if (c.List != list || c.Count != list.Count)
        {
            c.List = list;
            c.Count = list.Count;
            c.Idle = list.All(comp => EmptyCompTick(comp.GetType()));
        }
        return c.Idle;
    }

    private static bool EmptyCompTick(Type type)
    {
        if (!emptyCompTick.TryGetValue(type, out var empty))
            emptyCompTick[type] = empty = AccessTools.Method(type, nameof(WorldObjectComp.CompTick))?.DeclaringType == typeof(WorldObjectComp);
        return empty;
    }

    public static bool Prefix(WorldObject __instance)
    {
        if (!Enabled() || tickDelta == null || objectComps == null || __instance.GetType() != typeof(Settlement) || !UnityData.IsInMainThread || Blocked())
            return true;
        var settlement = (Settlement)__instance;
        // WorldObject.UpdateRateTicks / UpdateRateTickOffset (not overridden by Settlement, checked in Install/Blocked).
        var rate = WorldRendererUtility.WorldSelected ? 1 : 15;
        ref var delta = ref tickDelta(settlement);
        if (delta + 1 >= rate || GenTicks.IsTickInterval(Gen.HashOffset(settlement), rate))
            return true;
        // Contents: the trader's stock is the only thing DoTick would tick.
        var stock = settlement.trader?.GetDirectlyHeldThings();
        if (stock != null && stock.Count > 0 || !CompsIdle(settlement))
            return true;
        delta++;
        return false;
    }
}
