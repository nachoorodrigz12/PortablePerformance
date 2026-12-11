// Portable Performance — own implementation (MIT, see LICENSE). The five
// tweaks below reimplement, from scratch, the CONCEPTS of RimWorld-Modular
// Performance Tweaks (MIT, (c) Zzyxz; package Zzyxzz.ColonyPerformanceTweaks,
// commit e1f5e1b4778bb0e6ba02a5eb1543de21c61b2ac2): GatherableBatching,
// PenFoodCache, ItemAccessibility, MeleeAnimationIdle and CalmFlee. No line
// of that mod is copied; every body here is written against the verified
// RimWorld 1.7.5028 signatures/IL (documentacion/04_plan/PLAN_MAESTRO.md BP-53, lote L8c).
//
// Evidencia verificada (tmp\api-verified-game-dump-l8c.txt, generado con
// ApiVerifiedMetadataTool sobre Assembly-CSharp.dll 1.7.5028 rev893, mas
// desensamblado completo con tmp\IlBodyScanTool):
//   - RimWorld.CompHasGatherableBodyResource.CompTick(): void de instancia,
//     36 instrucciones/91 B. Si Active: gain = 1/(GatherResourcesIntervalDays
//     * 60000) (float), multiplicado por PawnUtility.BodyResourceGrowthSpeed
//     (Pawn) solo si parent castea a Pawn; fullness += gain, clamp a 1.
//     Getters Active (bool) y GatherResourcesIntervalDays (int) virtuales;
//     campo float fullness.
//   - RimWorld.FoodUtility.BestFoodSourceOnMap(Pawn getter, Pawn eater,
//     bool desperate, ThingDef& foodDef, FoodPreferability maxPref = 10,
//     bool allowPlant = true, bool allowDrug = true, bool allowCorpse = true,
//     bool allowDispenserFull = true, bool allowDispenserEmpty = true,
//     bool allowForbidden = false, bool allowSociallyImproper = false,
//     bool allowHarvest = false, bool forceScanWholeMap = false,
//     bool ignoreReservations = false, bool calculateWantedStackCount =
//     false, FoodPreferability minPrefOverride = 0, float? minNutrition =
//     null, bool allowVenerated = false): static Thing (19 parametros).
//   - RimWorld.PlayerItemAccessibilityUtility.Accessible(ThingDef, int,
//     Map): bool estatico, 35 instr/80 B: CacheAccessibleThings(map.Tile) y
//     escaneo lineal de cachedAccessibleThings sumando stackCount por def.
//     PossiblyAccessible(ThingDef, int, Map): bool estatico, 46 instr/98 B:
//     primero Accessible vanilla; si false, escaneo lineal de
//     cachedPossiblyAccessibleThings (ThingDefCount) sumando Count por def.
//     CacheAccessibleThings(PlanetTile) ya cachea por (tile, frame) en
//     cachedAccessibleThingsForTile/cachedAccessibleThingsForFrame.
//   - RimWorld.JobGiver_AnimalFlee.TryGiveJob(Pawn): Verse.AI.Job de
//     instancia (DistToDangerToFlee = 18, FleeDistance = 24).
//   - Melee Animation (mod ajeno, tipos AM.Idle.IdleControllerComp y
//     AM.Extensions.IsInAnimation(Pawn)): NO es del juego; se resuelve por
//     TypeByName en Install y, si el mod no esta activo o cambio su forma,
//     la feature queda auto-off con motivo visible (nunca parchea).
//
// Todas son APROXIMADAS por diseno y OFF por defecto (plan §2.1-2/D-02):
// cada una tiene toggle propio, Description con el motivo y estado en
// Diagnostics. Si una firma no matchea la identidad exacta (StrictMethod)
// o hay dueño ajeno (Compat.HasForeignOwners) o claim local ocupado
// (PatchRegistry.TryClaim), la feature queda OFF sin tocar vanilla.

using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace PortablePerformance;

// ---------------------------------------------------------------------------
// BP-53a: GatherableBatching — CompTick cada 60 ticks (escalonado por id).
// ---------------------------------------------------------------------------

/// <summary>
/// BP-53: batches <c>CompHasGatherableBodyResource.CompTick</c> to once every
/// 60 ticks per animal (staggered by thingIDNumber). On the batch tick it
/// applies sixty ticks of the exact vanilla gain
/// (1/(intervalDays*60000) * BodyResourceGrowthSpeed, clamped to 1);
/// on every other tick it skips the body entirely. Approximate: while
/// inactive or not spawned the batching defers to vanilla, and growth is
/// credited in 60-tick lumps instead of per tick, so a gatherable can be
/// observed full up to 59 ticks later than vanilla would show it.
/// Disabled by default (approximate, OFF).
/// </summary>
internal sealed class GatherableBatchingOptimization : IAdvancedOptimization
{
    public OptimizationDef GetDef() => Def;

    internal static readonly OptimizationDef Def = new OptimizationDef
    {
        Key = "gatherablebatching",
        Label = "Gatherable body-resource batching, 60t  (approximate, OFF)",
        Description = "OFF by default - APPROXIMATE (aproximada, OFF por defecto): CompHasGatherableBodyResource.CompTick " +
                      "runs only once every 60 ticks per animal (staggered), crediting sixty ticks of the vanilla " +
                      "fullness gain at once. A body resource can therefore appear full up to 59 ticks later than with " +
                      "vanilla per-tick growth, which can delay milking/shearing/gathering by under a second of game " +
                      "time. Unspawned or non-pawn parents, and intervalDays <= 0, always run vanilla. Default OFF (BP-53).",
        DefaultOn = false,
        Install = Install,
        Reset = Reset,
    };

    private const string Owner = "GatherableBatching";
    private const string HarmonyId = "PortablePerformance.Main";
    private const int IntervalTicks = 60;

    private const string OffByDefaultReason =
        "Off by default: approximate 60-tick batching of CompHasGatherableBodyResource.CompTick; fullness is " +
        "credited in 60-tick lumps, so a resource can show full up to 59 ticks later than vanilla. Enable only " +
        "if that delay is acceptable (BP-53).";

    private static CompatibilityGuard compatibility;
    private static int telemetrySlot = -1;
    private static bool installed;

    // Resolved strictly in Install: getters may be non-public in the
    // reference metadata, so they are invoked by reflection only on the
    // batch tick (once per 60 ticks per animal; cost is negligible).
    private static PropertyInfo activeProperty;
    private static PropertyInfo intervalDaysProperty;
    private static FieldInfo fullnessField;

    [ThreadStatic]
    private static int depth;

    private static void Install(Harmony harmony)
    {
        if (installed)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Installed (approximate by design, 60-tick batching; already installed).");
            return;
        }

        var target = PoExactStrict.Method(
            typeof(CompHasGatherableBodyResource), "CompTick", false, typeof(void));
        var active = StrictProperty(typeof(CompHasGatherableBodyResource), "Active", typeof(bool));
        var days = StrictProperty(typeof(CompHasGatherableBodyResource), "GatherResourcesIntervalDays", typeof(int));
        var fullness = AccessTools.Field(typeof(CompHasGatherableBodyResource), "fullness");
        if (fullness != null && (fullness.IsStatic || fullness.FieldType != typeof(float)))
            fullness = null;
        if (target == null || active == null || days == null || fullness == null)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: CompHasGatherableBodyResource.CompTick/Active/GatherResourcesIntervalDays/fullness did " +
                "not match the exact 1.7 shape (SKIP-DOCUMENTADO, BP-53). Nothing was patched; vanilla runs untouched.");
            Log.Warning("[Portable Performance] GatherableBatching skipped: a target did not match the exact " +
                "1.7 signature (SKIP-DOCUMENTADO, BP-53).");
            return;
        }

        if (Compat.HasForeignOwners(target, out var owners))
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: CompHasGatherableBodyResource.CompTick is patched by another mod: " + owners + " (BP-53).");
            Log.Warning("[Portable Performance] GatherableBatching is off: CompTick is patched by " + owners + " (BP-53).");
            return;
        }

        if (!PatchRegistry.TryClaim(target, Owner, PatchCategory.Gate))
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: CompHasGatherableBodyResource.CompTick is already owned by another local patch (BP-53).");
            return;
        }

        compatibility = Compat.GetGuard(Owner, target);
        telemetrySlot = Telemetry.Register("modular.gatherablebatching");
        activeProperty = active;
        intervalDaysProperty = days;
        fullnessField = fullness;
        depth = 0;

        var patched = new List<MethodBase>();
        try
        {
            harmony.Patch(target,
                prefix: new HarmonyMethod(typeof(GatherableBatchingOptimization), nameof(Prefix)));
            patched.Add(target);
        }
        catch (Exception ex)
        {
            foreach (var t in patched)
                harmony.Unpatch(t, HarmonyPatchType.Prefix, HarmonyId);
            compatibility = null;
            Diagnostics.SetAdvancedStatus(Def.Key, "Off: Harmony refused the CompTick hook: " + ex.Message);
            Log.Warning("[Portable Performance] GatherableBatching is off: Harmony refused a hook: " + ex.Message);
            return;
        }

        installed = true;
        Diagnostics.SetAdvancedStatus(Def.Key,
            "Installed (approximate by design): CompTick batched to every 60 ticks per animal with the " +
            "vanilla 60-tick gain credited at once. Default stays OFF (BP-53).");
        Log.Warning("[Portable Performance] GatherableBatching installed (approximate, 60-tick batching) (BP-53).");
    }

    private static void Reset()
    {
        installed = false;
        compatibility = null;
        depth = 0;
        activeProperty = null;
        intervalDaysProperty = null;
        fullnessField = null;

        var settings = PortablePerformanceMod.Settings;
        var enabled = settings != null && settings.GetAdvanced(Def.Key, Def.DefaultOn);
        Diagnostics.SetAdvancedStatus(Def.Key,
            enabled ? "Off: not installed." : OffByDefaultReason);
    }

    // Runs at most once per 60 ticks (staggered). The vanilla body is
    // otherwise skipped; on the batch tick the vanilla formula is applied
    // sixty times over in one credit. Any doubt runs vanilla untouched.
    public static bool Prefix(CompHasGatherableBodyResource __instance)
    {
        try
        {
            if (!installed || __instance == null || depth > 0 || !UnityData.IsInMainThread
                || activeProperty == null || intervalDaysProperty == null || fullnessField == null
                || !GuardAllows())
            {
                Telemetry.Miss(telemetrySlot);
                return true;
            }

            if (__instance.parent is not Pawn pawn || !pawn.Spawned)
            {
                Telemetry.Miss(telemetrySlot);
                return true;
            }

            var now = Find.TickManager != null ? Find.TickManager.TicksGame : -1;
            if (now < 0)
            {
                Telemetry.Miss(telemetrySlot);
                return true;
            }

            depth++;
            try
            {
                if ((now + pawn.thingIDNumber) % IntervalTicks != 0)
                {
                    Telemetry.Hit(telemetrySlot);
                    return false;
                }

                if (activeProperty.GetValue(__instance) is not true)
                {
                    // Vanilla CompTick is a no-op while inactive: identical.
                    Telemetry.Hit(telemetrySlot);
                    return false;
                }

                var days = (int)intervalDaysProperty.GetValue(__instance);
                if (days <= 0)
                {
                    Telemetry.Miss(telemetrySlot);
                    return true;
                }

                // Exact vanilla gain for one tick (verified IL), times 60.
                var gain = IntervalTicks * (1f / (days * 60000f))
                    * PawnUtility.BodyResourceGrowthSpeed(pawn);
                var full = (float)fullnessField.GetValue(__instance) + gain;
                if (full > 1f)
                    full = 1f;
                fullnessField.SetValue(__instance, full);
                Telemetry.Hit(telemetrySlot);
                return false;
            }
            finally
            {
                depth--;
            }
        }
        catch (Exception)
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }
    }

    private static bool GuardAllows()
    {
        string reason = null;
        if (compatibility != null && compatibility.Allows(out reason))
            return true;

        var status = "Off (runtime): " + (reason ?? "the GatherableBatching compatibility guard could not complete.");
        if (!Diagnostics.AdvancedStatus.TryGetValue(Def.Key, out var current) || current != status)
            Diagnostics.SetAdvancedStatus(Def.Key, status);
        return false;
    }

    private static PropertyInfo StrictProperty(Type declaringType, string name, Type propertyType)
    {
        var property = declaringType.GetProperty(name,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
        if (property == null || property.DeclaringType != declaringType
            || property.PropertyType != propertyType || property.GetIndexParameters().Length != 0
            || property.GetGetMethod(true) == null)
        {
            return null;
        }
        return property;
    }
}

// ---------------------------------------------------------------------------
// BP-53b: PenFoodCache — negative-result TTL on BestFoodSourceOnMap.
// ---------------------------------------------------------------------------

/// <summary>
/// BP-53: caches <em>negative</em> (no food found) results of
/// <c>FoodUtility.BestFoodSourceOnMap</c> per (map, eater, request flags)
/// for a configurable TTL (<c>PenFoodRememberTicks</c>, default 500 ticks,
/// clamped to [60, 2500] in settings). A fresh entry answers null without
/// rescanning the map. Spawning a nutrition-giving thing clears that map's
/// entries through the FishThingEvents bus. Approximate: food that becomes
/// available without spawning a nutrition thing (forbidden toggled off,
/// reservation released, a plant maturing) stays invisible until the TTL
/// expires, so a hungry pawn can be told there is no food for up to the
/// TTL. Only getter == eater, spawned, non-force-scan requests are cached.
/// Disabled by default (approximate, OFF).
/// </summary>
internal sealed class PenFoodCacheOptimization : IAdvancedOptimization
{
    public OptimizationDef GetDef() => Def;

    internal static readonly OptimizationDef Def = new OptimizationDef
    {
        Key = "penfoodcache",
        Label = "Pen food 'none found' cache, TTL ticks  (approximate, OFF)",
        Description = "OFF by default - APPROXIMATE (aproximada, OFF por defecto): when BestFoodSourceOnMap finds no " +
                      "food for a pawn (getter == eater), the negative answer is remembered per map/pawn/request " +
                      "for a configurable TTL (settings penFoodRememberTicks, default 500 ticks, range 60-2500) " +
                      "instead of rescanning the map. Spawning a nutrition-giving thing clears the map instantly, " +
                      "but food becoming available any other way (unforbidding, a plant maturing, a reservation " +
                      "released) stays invisible until the TTL expires, so the pawn can go hungry for up to the TTL. " +
                      "Default OFF (BP-53).",
        DefaultOn = false,
        Install = Install,
        Reset = Reset,
    };

    private const string Owner = "PenFoodCache";
    private const string HarmonyId = "PortablePerformance.Main";
    private const int MaxEntriesPerMap = 256;

    private const string OffByDefaultReason =
        "Off by default: approximate negative-result TTL cache of FoodUtility.BestFoodSourceOnMap (default " +
        "500 ticks, configurable 60-2500); food appearing without a nutrition-thing spawn can stay invisible " +
        "until the TTL expires (BP-53).";

    internal struct PenKey : IEquatable<PenKey>
    {
        internal int MapId;
        internal int EaterId;
        internal int Flags;
        internal FoodPreferability MaxPref;
        internal FoodPreferability MinPrefOverride;

        public bool Equals(PenKey other)
            => MapId == other.MapId && EaterId == other.EaterId && Flags == other.Flags
               && MaxPref == other.MaxPref && MinPrefOverride == other.MinPrefOverride;

        public override bool Equals(object obj) => obj is PenKey other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                var hash = MapId;
                hash = hash * 397 ^ EaterId;
                hash = hash * 397 ^ Flags;
                hash = hash * 397 ^ (int)MaxPref;
                hash = hash * 397 ^ (int)MinPrefOverride;
                return hash;
            }
        }
    }

    internal struct PenState
    {
        internal bool Valid;
        internal PenKey Key;
    }

    private static readonly Dictionary<int, Dictionary<PenKey, int>> byMap = new();
    private static CompatibilityGuard compatibility;
    private static int telemetrySlot = -1;
    private static bool installed;

    [ThreadStatic]
    private static int depth;

    private static void Install(Harmony harmony)
    {
        if (installed)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Installed (approximate by design, negative-result TTL cache; already installed).");
            return;
        }

        var target = PoExactStrict.Method(
            typeof(FoodUtility), "BestFoodSourceOnMap", true, typeof(Thing),
            typeof(Pawn), typeof(Pawn), typeof(bool), typeof(ThingDef).MakeByRefType(),
            typeof(FoodPreferability),
            typeof(bool), typeof(bool), typeof(bool), typeof(bool), typeof(bool),
            typeof(bool), typeof(bool), typeof(bool), typeof(bool), typeof(bool),
            typeof(bool),
            typeof(FoodPreferability), typeof(float?), typeof(bool));
        if (target == null)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: FoodUtility.BestFoodSourceOnMap did not match the exact 1.7 signature " +
                "(SKIP-DOCUMENTADO, BP-53). Nothing was patched; vanilla runs untouched.");
            Log.Warning("[Portable Performance] PenFoodCache skipped: BestFoodSourceOnMap did not match the " +
                "exact 1.7 signature (SKIP-DOCUMENTADO, BP-53).");
            return;
        }

        if (Compat.HasForeignOwners(target, out var owners))
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: FoodUtility.BestFoodSourceOnMap is patched by another mod: " + owners + " (BP-53).");
            Log.Warning("[Portable Performance] PenFoodCache is off: BestFoodSourceOnMap is patched by " +
                owners + " (BP-53).");
            return;
        }

        if (!PatchRegistry.TryClaim(target, Owner, PatchCategory.Cache))
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: FoodUtility.BestFoodSourceOnMap is already owned by another local patch (BP-53).");
            return;
        }

        compatibility = Compat.GetGuard(Owner, target);
        telemetrySlot = Telemetry.Register("modular.penfoodcache");
        depth = 0;
        FishThingEvents.Spawned += OnThingSpawned;

        var patched = new List<MethodBase>();
        try
        {
            harmony.Patch(target,
                prefix: new HarmonyMethod(typeof(PenFoodCacheOptimization), nameof(Prefix)),
                postfix: new HarmonyMethod(typeof(PenFoodCacheOptimization), nameof(Postfix)));
            patched.Add(target);
        }
        catch (Exception ex)
        {
            FishThingEvents.Spawned -= OnThingSpawned;
            foreach (var t in patched)
            {
                harmony.Unpatch(t, HarmonyPatchType.Prefix, HarmonyId);
                harmony.Unpatch(t, HarmonyPatchType.Postfix, HarmonyId);
            }
            compatibility = null;
            Diagnostics.SetAdvancedStatus(Def.Key, "Off: Harmony refused the BestFoodSourceOnMap hook: " + ex.Message);
            Log.Warning("[Portable Performance] PenFoodCache is off: Harmony refused a hook: " + ex.Message);
            return;
        }

        installed = true;
        Diagnostics.SetAdvancedStatus(Def.Key,
            "Installed (approximate by design): negative BestFoodSourceOnMap answers remembered for the " +
            "configured TTL (default 500t); spawning nutrition clears the map. Default stays OFF (BP-53).");
        Log.Warning("[Portable Performance] PenFoodCache installed (approximate, negative-result TTL) (BP-53).");
    }

    private static void Reset()
    {
        installed = false;
        compatibility = null;
        depth = 0;
        byMap.Clear();
        FishThingEvents.Spawned -= OnThingSpawned;

        var settings = PortablePerformanceMod.Settings;
        var enabled = settings != null && settings.GetAdvanced(Def.Key, Def.DefaultOn);
        Diagnostics.SetAdvancedStatus(Def.Key,
            enabled ? "Off: not installed." : OffByDefaultReason);
    }

    private static int TtlTicks()
    {
        var settings = PortablePerformanceMod.Settings;
        var ttl = settings != null ? settings.PenFoodRememberTicks : 500;
        if (ttl < 60) ttl = 60;
        if (ttl > 2500) ttl = 2500;
        return ttl;
    }

    private static int NowTicks() => Find.TickManager != null ? Find.TickManager.TicksGame : -1;

    private static void OnThingSpawned(Thing thing)
    {
        if (!installed || thing == null || thing.Map == null)
            return;
        try
        {
            if (thing.def != null && thing.def.IsNutritionGivingIngestible && thing is not Plant
                && byMap.TryGetValue(thing.Map.uniqueID, out var entries))
            {
                entries.Clear();
            }
        }
        catch (Exception)
        {
            // Bus handler must never disturb other subscribers.
        }
    }

    public static bool Prefix(
        Pawn getter, Pawn eater, bool desperate, ref ThingDef foodDef,
        FoodPreferability maxPref, bool allowPlant, bool allowDrug, bool allowCorpse,
        bool allowDispenserFull, bool allowDispenserEmpty, bool allowForbidden,
        bool allowSociallyImproper, bool allowHarvest, bool forceScanWholeMap,
        bool ignoreReservations, bool calculateWantedStackCount,
        FoodPreferability minPrefOverride, bool allowVenerated,
        ref Thing __result, out PenState __state)
    {
        __state = default;
        try
        {
            if (!installed || getter == null || eater == null || getter != eater
                || forceScanWholeMap || calculateWantedStackCount
                || !getter.Spawned || getter.Map == null
                || depth > 0 || !UnityData.IsInMainThread || !GuardAllows())
            {
                Telemetry.Miss(telemetrySlot);
                return true;
            }

            var now = NowTicks();
            if (now < 0)
            {
                Telemetry.Miss(telemetrySlot);
                return true;
            }

            var key = new PenKey
            {
                MapId = getter.Map.uniqueID,
                EaterId = eater.thingIDNumber,
                MaxPref = maxPref,
                MinPrefOverride = minPrefOverride,
                Flags = (desperate ? 1 : 0) | (allowPlant ? 2 : 0) | (allowDrug ? 4 : 0)
                        | (allowCorpse ? 8 : 0) | (allowDispenserFull ? 16 : 0)
                        | (allowDispenserEmpty ? 32 : 0) | (allowForbidden ? 64 : 0)
                        | (allowSociallyImproper ? 128 : 0) | (allowHarvest ? 256 : 0)
                        | (ignoreReservations ? 512 : 0) | (allowVenerated ? 1024 : 0),
            };

            if (byMap.TryGetValue(key.MapId, out var entries)
                && entries.TryGetValue(key, out var until) && now < until)
            {
                // Serve the remembered "no food" without rescanning. The
                // state is invalidated so the postfix does not extend the TTL.
                __state = default;
                __result = null;
                foodDef = null;
                Telemetry.Hit(telemetrySlot);
                return false;
            }

            __state = new PenState { Valid = true, Key = key };
            Telemetry.Miss(telemetrySlot);
            depth++;
            return true;
        }
        catch (Exception)
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }
    }

    public static void Postfix(Pawn getter, Thing __result, PenState __state)
    {
        if (__state.Valid && depth > 0)
            depth--;
        if (!__state.Valid || __result != null || getter == null || getter.Map == null || !installed)
            return;

        try
        {
            var now = NowTicks();
            if (now < 0)
                return;
            var mapId = getter.Map.uniqueID;
            if (!byMap.TryGetValue(mapId, out var entries))
            {
                entries = new Dictionary<PenKey, int>();
                byMap[mapId] = entries;
            }
            if (entries.Count > MaxEntriesPerMap)
            {
                List<PenKey> expired = null;
                foreach (var kv in entries)
                {
                    if (kv.Value <= now)
                    {
                        expired ??= new List<PenKey>();
                        expired.Add(kv.Key);
                    }
                }
                if (expired != null)
                {
                    foreach (var k in expired)
                        entries.Remove(k);
                }
            }
            entries[__state.Key] = now + TtlTicks();
        }
        catch (Exception)
        {
            // Cache bookkeeping must never break the food search result.
        }
    }

    private static bool GuardAllows()
    {
        string reason = null;
        if (compatibility != null && compatibility.Allows(out reason))
            return true;

        var status = "Off (runtime): " + (reason ?? "the PenFoodCache compatibility guard could not complete.");
        if (!Diagnostics.AdvancedStatus.TryGetValue(Def.Key, out var current) || current != status)
            Diagnostics.SetAdvancedStatus(Def.Key, status);
        return false;
    }
}

// ---------------------------------------------------------------------------
// BP-53c: ItemAccessibility — per-def sums with frame/tick window.
// ---------------------------------------------------------------------------

/// <summary>
/// BP-53: replaces the per-call linear scans behind
/// <c>PlayerItemAccessibilityUtility.Accessible</c>/<c>PossiblyAccessible</c>
/// with per-def sums rebuilt at most once per (frame, tile, tick) window.
/// Vanilla already caches the underlying thing lists per (tile, frame);
/// this additionally avoids rescanning them for every query in the same
/// tick. Approximate: things consumed/produced mid-tick are only reflected
/// in the sums from the next tick (or next cache frame) on, so a query in
/// the same tick can answer with a just-stale total. Disabled by default
/// (approximate, OFF).
/// </summary>
internal sealed class ItemAccessibilityOptimization : IAdvancedOptimization
{
    public OptimizationDef GetDef() => Def;

    internal static readonly OptimizationDef Def = new OptimizationDef
    {
        Key = "itemaccessibility",
        Label = "Item accessibility per-def sums, frame/tick window  (approximate, OFF)",
        Description = "OFF by default - APPROXIMATE (aproximada, OFF por defecto): Accessible/PossiblyAccessible " +
                      "keep per-def totals for the current frame+tick window instead of rescanning the accessible " +
                      "lists on every call. Things consumed or produced mid-tick are reflected only from the next " +
                      "tick on, so a same-tick answer can use a just-stale total (e.g. a quest reward check still " +
                      "counting an item that was just consumed, or missing one just produced). Default OFF (BP-53).",
        DefaultOn = false,
        Install = Install,
        Reset = Reset,
    };

    private const string Owner = "ItemAccessibility";
    private const string HarmonyId = "PortablePerformance.Main";

    private const string OffByDefaultReason =
        "Off by default: approximate frame/tick-window sums over PlayerItemAccessibilityUtility lists; mid-tick " +
        "item changes are seen only from the next tick (BP-53).";

    private static readonly Dictionary<ThingDef, int> accessibleSums = new();
    private static readonly Dictionary<ThingDef, int> possiblySums = new();
    private static CompatibilityGuard compatibility;
    private static int telemetrySlot = -1;
    private static bool installed;
    private static bool sumsValid;
    private static int sumsFrame = -1;
    private static int sumsTick = -1;
    private static PlanetTile sumsTile;

    // CacheAccessibleThings builder, bound strictly in Install (the method
    // is not public in the reference metadata the project compiles against).
    private static Action<PlanetTile> cacheAccessibleThings;

    // Strict static fields of the utility, resolved in Install.
    private static AccessTools.FieldRef<List<Thing>> accessibleThingsField;
    private static AccessTools.FieldRef<List<ThingDefCount>> possiblyThingsField;
    private static AccessTools.FieldRef<int> frameField;
    private static AccessTools.FieldRef<PlanetTile> tileField;

    [ThreadStatic]
    private static int depth;

    private static void Install(Harmony harmony)
    {
        if (installed)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Installed (approximate by design, frame/tick window sums; already installed).");
            return;
        }

        var accessible = PoExactStrict.Method(
            typeof(PlayerItemAccessibilityUtility), "Accessible", true, typeof(bool),
            typeof(ThingDef), typeof(int), typeof(Map));
        var possibly = PoExactStrict.Method(
            typeof(PlayerItemAccessibilityUtility), "PossiblyAccessible", true, typeof(bool),
            typeof(ThingDef), typeof(int), typeof(Map));
        var cacheMethod = PoExactStrict.Method(
            typeof(PlayerItemAccessibilityUtility), "CacheAccessibleThings", true, typeof(void),
            typeof(PlanetTile));

        var accField = StrictStaticField(typeof(PlayerItemAccessibilityUtility),
            "cachedAccessibleThings", typeof(List<Thing>));
        var posField = StrictStaticField(typeof(PlayerItemAccessibilityUtility),
            "cachedPossiblyAccessibleThings", typeof(List<ThingDefCount>));
        var frmField = StrictStaticField(typeof(PlayerItemAccessibilityUtility),
            "cachedAccessibleThingsForFrame", typeof(int));
        var tilField = StrictStaticField(typeof(PlayerItemAccessibilityUtility),
            "cachedAccessibleThingsForTile", typeof(PlanetTile));

        if (accessible == null || possibly == null || cacheMethod == null
            || accField == null || posField == null || frmField == null || tilField == null)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: PlayerItemAccessibilityUtility targets or cached-list fields did not match the exact " +
                "1.7 shape (SKIP-DOCUMENTADO, BP-53). Nothing was patched; vanilla runs untouched.");
            Log.Warning("[Portable Performance] ItemAccessibility skipped: a target or field did not match the " +
                "exact 1.7 shape (SKIP-DOCUMENTADO, BP-53).");
            return;
        }

        var targets = new MethodBase[] { accessible, possibly };
        foreach (var target in targets)
        {
            if (Compat.HasForeignOwners(target, out var owners))
            {
                Diagnostics.SetAdvancedStatus(Def.Key,
                    "Off: a PlayerItemAccessibilityUtility target is patched by another mod: " + owners + " (BP-53).");
                Log.Warning("[Portable Performance] ItemAccessibility is off: a target is patched by " + owners + " (BP-53).");
                return;
            }
        }

        foreach (var target in targets)
        {
            if (!PatchRegistry.TryClaim(target, Owner, PatchCategory.Cache))
            {
                Diagnostics.SetAdvancedStatus(Def.Key,
                    "Off: a PlayerItemAccessibilityUtility target is already owned by another local patch (BP-53).");
                return;
            }
        }

        try
        {
            cacheAccessibleThings = AccessTools.MethodDelegate<Action<PlanetTile>>(cacheMethod);
        }
        catch (Exception ex)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: could not bind CacheAccessibleThings(PlanetTile): " + ex.Message + " (BP-53).");
            Log.Warning("[Portable Performance] ItemAccessibility is off: CacheAccessibleThings bind failed: " +
                ex.Message + " (BP-53).");
            return;
        }

        accessibleThingsField = AccessTools.StaticFieldRefAccess<List<Thing>>(accField);
        possiblyThingsField = AccessTools.StaticFieldRefAccess<List<ThingDefCount>>(posField);
        frameField = AccessTools.StaticFieldRefAccess<int>(frmField);
        tileField = AccessTools.StaticFieldRefAccess<PlanetTile>(tilField);
        compatibility = Compat.GetGuard(Owner, targets);
        telemetrySlot = Telemetry.Register("modular.itemaccessibility");
        depth = 0;
        sumsValid = false;

        var patched = new List<MethodBase>();
        try
        {
            harmony.Patch(accessible,
                prefix: new HarmonyMethod(typeof(ItemAccessibilityOptimization), nameof(AccessiblePrefix)));
            patched.Add(accessible);
            harmony.Patch(possibly,
                prefix: new HarmonyMethod(typeof(ItemAccessibilityOptimization), nameof(PossiblyPrefix)));
            patched.Add(possibly);
        }
        catch (Exception ex)
        {
            foreach (var t in patched)
                harmony.Unpatch(t, HarmonyPatchType.Prefix, HarmonyId);
            compatibility = null;
            Diagnostics.SetAdvancedStatus(Def.Key, "Off: Harmony refused an accessibility hook: " + ex.Message);
            Log.Warning("[Portable Performance] ItemAccessibility is off: Harmony refused a hook: " + ex.Message);
            return;
        }

        installed = true;
        Diagnostics.SetAdvancedStatus(Def.Key,
            "Installed (approximate by design): Accessible/PossiblyAccessible answered from per-def sums " +
            "rebuilt at most once per frame+tick window. Default stays OFF (BP-53).");
        Log.Warning("[Portable Performance] ItemAccessibility installed (approximate, frame/tick window) (BP-53).");
    }

    private static void Reset()
    {
        installed = false;
        compatibility = null;
        depth = 0;
        sumsValid = false;
        accessibleSums.Clear();
        possiblySums.Clear();
        cacheAccessibleThings = null;
        accessibleThingsField = null;
        possiblyThingsField = null;
        frameField = null;
        tileField = null;

        var settings = PortablePerformanceMod.Settings;
        var enabled = settings != null && settings.GetAdvanced(Def.Key, Def.DefaultOn);
        Diagnostics.SetAdvancedStatus(Def.Key,
            enabled ? "Off: not installed." : OffByDefaultReason);
    }

    private static bool EnsureSums(Map map)
    {
        if (map == null || cacheAccessibleThings == null || accessibleThingsField == null
            || possiblyThingsField == null || frameField == null || tileField == null)
        {
            return false;
        }

        cacheAccessibleThings(map.Tile);
        var frame = frameField();
        var tile = tileField();
        var tick = Find.TickManager != null ? Find.TickManager.TicksGame : -1;
        if (tick < 0)
            return false;
        if (sumsValid && frame == sumsFrame && tick == sumsTick && tile == sumsTile)
            return true;

        var things = accessibleThingsField();
        var possibly = possiblyThingsField();
        if (things == null || possibly == null)
            return false;

        accessibleSums.Clear();
        for (var i = 0; i < things.Count; i++)
        {
            var t = things[i];
            if (t != null && t.def != null)
            {
                accessibleSums.TryGetValue(t.def, out var n);
                accessibleSums[t.def] = n + t.stackCount;
            }
        }
        possiblySums.Clear();
        for (var i = 0; i < possibly.Count; i++)
        {
            var c = possibly[i];
            if (c.ThingDef != null)
            {
                possiblySums.TryGetValue(c.ThingDef, out var n);
                possiblySums[c.ThingDef] = n + c.Count;
            }
        }

        sumsFrame = frame;
        sumsTick = tick;
        sumsTile = tile;
        sumsValid = true;
        return true;
    }

    private static int Sum(Dictionary<ThingDef, int> sums, ThingDef thing)
        => thing != null && sums.TryGetValue(thing, out var n) ? n : 0;

    public static bool AccessiblePrefix(ThingDef thing, int count, Map map, ref bool __result)
    {
        try
        {
            if (!installed || thing == null || map == null || depth > 0
                || !UnityData.IsInMainThread || !GuardAllows())
            {
                Telemetry.Miss(telemetrySlot);
                return true;
            }
            depth++;
            try
            {
                if (!EnsureSums(map))
                {
                    Telemetry.Miss(telemetrySlot);
                    return true;
                }
                __result = Sum(accessibleSums, thing) >= count;
                Telemetry.Hit(telemetrySlot);
                return false;
            }
            finally
            {
                depth--;
            }
        }
        catch (Exception)
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }
    }

    public static bool PossiblyPrefix(ThingDef thing, int count, Map map, ref bool __result)
    {
        try
        {
            if (!installed || thing == null || map == null || depth > 0
                || !UnityData.IsInMainThread || !GuardAllows())
            {
                Telemetry.Miss(telemetrySlot);
                return true;
            }
            depth++;
            try
            {
                if (!EnsureSums(map))
                {
                    Telemetry.Miss(telemetrySlot);
                    return true;
                }
                // Vanilla structure: accessible total first, then the
                // possibly-accessible (craftable/butcherable/smeltable...) total.
                __result = Sum(accessibleSums, thing) >= count
                           || Sum(possiblySums, thing) >= count;
                Telemetry.Hit(telemetrySlot);
                return false;
            }
            finally
            {
                depth--;
            }
        }
        catch (Exception)
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }
    }

    private static bool GuardAllows()
    {
        string reason = null;
        if (compatibility != null && compatibility.Allows(out reason))
            return true;

        var status = "Off (runtime): " + (reason ?? "the ItemAccessibility compatibility guard could not complete.");
        if (!Diagnostics.AdvancedStatus.TryGetValue(Def.Key, out var current) || current != status)
            Diagnostics.SetAdvancedStatus(Def.Key, status);
        return false;
    }

    private static FieldInfo StrictStaticField(Type declaringType, string name, Type fieldType)
    {
        var field = AccessTools.Field(declaringType, name);
        if (field == null || field.DeclaringType != declaringType
            || !field.IsStatic || field.FieldType != fieldType)
        {
            return null;
        }
        return field;
    }
}

// ---------------------------------------------------------------------------
// BP-53d: MeleeAnimationIdle — only with the Melee Animation mod present.
// ---------------------------------------------------------------------------

/// <summary>
/// BP-53: skips the Melee Animation mod's idle controller
/// (<c>AM.Idle.IdleControllerComp.CompTick</c>) for animals whose dodge
/// offsets/velocities are all effectively zero and that are not in an
/// animation. This targets a <em>foreign mod's</em> types resolved by name
/// at Install: if Melee Animation is not active, or its types/fields/method
/// changed shape, this feature auto-offs with the reason visible and
/// patches nothing. Approximate, default ON since L13: with the mod
/// absent it auto-offs visibly in Diagnostics (nothing patched); with
/// the mod present, a skipped CompTick can miss one tick of idle-motion
/// bookkeeping the mod would have done.
/// </summary>
internal sealed class MeleeAnimationIdleOptimization : IAdvancedOptimization
{
    public OptimizationDef GetDef() => Def;

    internal static readonly OptimizationDef Def = new OptimizationDef
    {
        Key = "meleeanimationidle",
        Label = "Melee Animation idle skip (needs that mod)  (approximate)",
        Description = "APPROXIMATE and only useful with the Melee Animation mod installed: skips its " +
                      "AM.Idle.IdleControllerComp.CompTick for animals with effectively zero dodge " +
                      "offset/velocity that are not in an animation. Off by default (advanced, BP-53): it " +
                      "depends on the shape of another mod's controller; if Melee Animation is not active " +
                      "(or changed its shape), this auto-offs with the reason shown in Diagnostics and " +
                      "patches nothing. When the mod is present, a skipped tick can miss one tick of " +
                      "idle-motion bookkeeping.",
        DefaultOn = false,
        Install = Install,
        Reset = Reset,
    };

    private const string Owner = "MeleeAnimationIdle";
    private const string HarmonyId = "PortablePerformance.Main";
    private const string CompTypeName = "AM.Idle.IdleControllerComp";
    private const string ExtensionsTypeName = "AM.Extensions";

    private const string DisabledReason =
        "Disabled in settings: approximate idle-skip for the Melee Animation mod's controller; auto-off when " +
        "that mod is absent or changed shape (BP-53).";

    private static CompatibilityGuard compatibility;
    private static int telemetrySlot = -1;
    private static bool installed;
    private static Type compType;
    private static Func<Pawn, bool> isInAnimation;
    private static FieldInfo rotOffsetField;
    private static FieldInfo rotVelocityField;
    private static FieldInfo posOffsetField;
    private static FieldInfo posVelocityField;

    [ThreadStatic]
    private static int depth;

    private static void Install(Harmony harmony)
    {
        if (installed)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Installed (Melee Animation present; approximate idle skip; already installed).");
            return;
        }

        var resolvedComp = AccessTools.TypeByName(CompTypeName);
        if (resolvedComp == null)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off (auto-off): the Melee Animation mod is not present (" + CompTypeName +
                " not found in any loaded assembly); nothing was patched (BP-53).");
            // L13: sin Log.Warning en cada arranque (default ON pero mod
            // ausente en la mayoria de instalaciones); el auto-off visible
            // vive en Diagnostics.
            return;
        }

        var extensions = AccessTools.TypeByName(ExtensionsTypeName);
        var inAnimationMethod = extensions != null
            ? AccessTools.Method(extensions, "IsInAnimation", new[] { typeof(Pawn) })
            : null;
        var inAnimation = inAnimationMethod as MethodInfo;
        if (inAnimation == null || inAnimation.DeclaringType != extensions
            || inAnimation.ReturnType != typeof(bool)
            || inAnimation.GetParameters().Length != 1
            || inAnimation.GetParameters()[0].ParameterType != typeof(Pawn))
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off (auto-off): Melee Animation is present but " + ExtensionsTypeName +
                ".IsInAnimation(Pawn) did not match the expected shape; nothing was patched (BP-53).");
            Log.Warning("[Portable Performance] MeleeAnimationIdle auto-off: AM.Extensions.IsInAnimation shape " +
                "mismatch (BP-53).");
            return;
        }

        var rotOffset = StrictInstanceField(resolvedComp, "dodgeRotationOffset", typeof(float));
        var rotVelocity = StrictInstanceField(resolvedComp, "dodgeRotationVelocity", typeof(float));
        var posOffset = StrictInstanceField(resolvedComp, "dodgePositionOffset", typeof(Vector2));
        var posVelocity = StrictInstanceField(resolvedComp, "dodgePositionVelocity", typeof(Vector2));
        var compTick = AccessTools.DeclaredMethod(resolvedComp, "CompTick") as MethodInfo;
        if (rotOffset == null || rotVelocity == null || posOffset == null || posVelocity == null
            || compTick == null || compTick.DeclaringType != resolvedComp || compTick.IsStatic
            || compTick.ReturnType != typeof(void) || compTick.GetParameters().Length != 0)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off (auto-off): Melee Animation changed shape (idle fields or CompTick did not match); " +
                "nothing was patched (BP-53).");
            Log.Warning("[Portable Performance] MeleeAnimationIdle auto-off: Melee Animation shape mismatch (BP-53).");
            return;
        }

        Func<Pawn, bool> isInAnim;
        try
        {
            isInAnim = AccessTools.MethodDelegate<Func<Pawn, bool>>(inAnimation);
        }
        catch (Exception ex)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off (auto-off): could not bind AM.Extensions.IsInAnimation: " + ex.Message + " (BP-53).");
            Log.Warning("[Portable Performance] MeleeAnimationIdle auto-off: IsInAnimation bind failed: " + ex.Message);
            return;
        }

        if (Compat.HasForeignOwners(compTick, out var owners))
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: " + CompTypeName + ".CompTick is patched by another mod: " + owners + " (BP-53).");
            Log.Warning("[Portable Performance] MeleeAnimationIdle is off: CompTick is patched by " + owners + " (BP-53).");
            return;
        }

        if (!PatchRegistry.TryClaim(compTick, Owner, PatchCategory.Gate))
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: " + CompTypeName + ".CompTick is already owned by another local patch (BP-53).");
            return;
        }

        compatibility = Compat.GetGuard(Owner, compTick);
        telemetrySlot = Telemetry.Register("modular.meleeanimationidle");
        compType = resolvedComp;
        isInAnimation = isInAnim;
        rotOffsetField = rotOffset;
        rotVelocityField = rotVelocity;
        posOffsetField = posOffset;
        posVelocityField = posVelocity;
        depth = 0;

        var patched = new List<MethodBase>();
        try
        {
            harmony.Patch(compTick,
                prefix: new HarmonyMethod(typeof(MeleeAnimationIdleOptimization), nameof(Prefix)));
            patched.Add(compTick);
        }
        catch (Exception ex)
        {
            foreach (var t in patched)
                harmony.Unpatch(t, HarmonyPatchType.Prefix, HarmonyId);
            compatibility = null;
            Diagnostics.SetAdvancedStatus(Def.Key, "Off: Harmony refused the idle CompTick hook: " + ex.Message);
            Log.Warning("[Portable Performance] MeleeAnimationIdle is off: Harmony refused a hook: " + ex.Message);
            return;
        }

        installed = true;
        Diagnostics.SetAdvancedStatus(Def.Key,
            "Installed (Melee Animation present; approximate by design): idle CompTick skipped for quiet " +
            "animals with zero effectively dodge motion. Default ON (BP-53, L13).");
        Log.Warning("[Portable Performance] MeleeAnimationIdle installed (approximate; Melee Animation present) (BP-53).");
    }

    private static void Reset()
    {
        installed = false;
        compatibility = null;
        depth = 0;
        compType = null;
        isInAnimation = null;
        rotOffsetField = null;
        rotVelocityField = null;
        posOffsetField = null;
        posVelocityField = null;

        var settings = PortablePerformanceMod.Settings;
        var enabled = settings != null && settings.GetAdvanced(Def.Key, Def.DefaultOn);
        Diagnostics.SetAdvancedStatus(Def.Key,
            enabled ? "Off: not installed." : DisabledReason);
    }

    public static bool Prefix(ThingComp __instance)
    {
        try
        {
            if (!installed || __instance == null || compType == null
                || !compType.IsInstanceOfType(__instance) || depth > 0
                || !UnityData.IsInMainThread || !GuardAllows()
                || rotOffsetField == null || rotVelocityField == null
                || posOffsetField == null || posVelocityField == null || isInAnimation == null)
            {
                Telemetry.Miss(telemetrySlot);
                return true;
            }

            if (__instance.parent is not Pawn pawn || !pawn.RaceProps.Animal)
            {
                Telemetry.Miss(telemetrySlot);
                return true;
            }

            depth++;
            try
            {
                var rotOffset = (float)rotOffsetField.GetValue(__instance);
                var rotVelocity = (float)rotVelocityField.GetValue(__instance);
                var posOffset = (Vector2)posOffsetField.GetValue(__instance);
                var posVelocity = (Vector2)posVelocityField.GetValue(__instance);
                if (Mathf.Abs(rotOffset) > 0.001f || Mathf.Abs(rotVelocity) > 0.001f
                    || posOffset.sqrMagnitude > 1e-6f || posVelocity.sqrMagnitude > 1e-6f
                    || isInAnimation(pawn))
                {
                    Telemetry.Miss(telemetrySlot);
                    return true;
                }

                Telemetry.Hit(telemetrySlot);
                return false;
            }
            finally
            {
                depth--;
            }
        }
        catch (Exception)
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }
    }

    private static bool GuardAllows()
    {
        string reason = null;
        if (compatibility != null && compatibility.Allows(out reason))
            return true;

        var status = "Off (runtime): " + (reason ?? "the MeleeAnimationIdle compatibility guard could not complete.");
        if (!Diagnostics.AdvancedStatus.TryGetValue(Def.Key, out var current) || current != status)
            Diagnostics.SetAdvancedStatus(Def.Key, status);
        return false;
    }

    private static FieldInfo StrictInstanceField(Type declaringType, string name, Type fieldType)
    {
        var field = AccessTools.Field(declaringType, name);
        if (field == null || field.DeclaringType != declaringType
            || field.IsStatic || field.FieldType != fieldType)
        {
            return null;
        }
        return field;
    }
}

// ---------------------------------------------------------------------------
// BP-53e: CalmFlee — quiet-animal flee re-check throttle.
// ---------------------------------------------------------------------------

/// <summary>
/// BP-53: throttles <c>JobGiver_AnimalFlee.TryGiveJob</c> for calm player
/// animals. If no danger is within 32 cells (danger set refreshed every
/// 15 ticks per map) and the last full evaluation returned no job, the
/// pawn is not re-evaluated for 250 ticks (quiet window). Eligible pawns
/// only (spawned, non-predator, not downed/mental-state/lord/roped);
/// danger-near or ineligible pawns always run vanilla. Approximate: a
/// threat appearing at intermediate distance can be missed for up to the
/// quiet window, delaying the flee reaction. Disabled by default.
/// </summary>
internal sealed class CalmFleeOptimization : IAdvancedOptimization
{
    public OptimizationDef GetDef() => Def;

    internal static readonly OptimizationDef Def = new OptimizationDef
    {
        Key = "calmflee",
        Label = "Calm-animal flee throttle, 250t quiet  (approximate, OFF)",
        Description = "OFF by default - APPROXIMATE (aproximada, OFF por defecto): for calm player animals with no " +
                      "danger within 32 cells (danger set refreshed every 15 ticks), JobGiver_AnimalFlee.TryGiveJob " +
                      "is skipped for 250 ticks after a full evaluation found nothing to flee from. A threat that " +
                      "appears mid-window at intermediate distance can therefore be noticed up to 250 ticks late " +
                      "and delay the animal's flee reaction. Predators, downed, mental-state, lorded or roped " +
                      "animals always run vanilla. Default OFF (BP-53).",
        DefaultOn = false,
        Install = Install,
        Reset = Reset,
    };

    private const string Owner = "CalmFlee";
    private const string HarmonyId = "PortablePerformance.Main";
    private const int QuietTicks = 250;
    private const int DangerRefreshTicks = 15;
    private const float NearDistance = 32f;

    private const string OffByDefaultReason =
        "Off by default: approximate 250-tick quiet throttle on JobGiver_AnimalFlee.TryGiveJob with a 15-tick " +
        "danger refresh; a mid-window threat can be noticed up to 250 ticks late (BP-53).";

    private sealed class DangerList
    {
        internal int Until = -1;
        internal readonly List<IntVec3> Cells = new();
        internal readonly List<float> RadiusSquared = new();
    }

    private static readonly Dictionary<int, int> quietUntil = new();
    private static readonly Dictionary<int, DangerList> dangerByMap = new();
    private static CompatibilityGuard compatibility;
    private static int telemetrySlot = -1;
    private static bool installed;

    [ThreadStatic]
    private static int depth;

    private static void Install(Harmony harmony)
    {
        if (installed)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Installed (approximate by design, 250t quiet / 15t danger refresh; already installed).");
            return;
        }

        var target = PoExactStrict.Method(
            typeof(JobGiver_AnimalFlee), "TryGiveJob", false, typeof(Job), typeof(Pawn));
        if (target == null)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: JobGiver_AnimalFlee.TryGiveJob(Pawn) did not match the exact 1.7 signature " +
                "(SKIP-DOCUMENTADO, BP-53). Nothing was patched; vanilla runs untouched.");
            Log.Warning("[Portable Performance] CalmFlee skipped: TryGiveJob did not match the exact 1.7 " +
                "signature (SKIP-DOCUMENTADO, BP-53).");
            return;
        }

        if (Compat.HasForeignOwners(target, out var owners))
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: JobGiver_AnimalFlee.TryGiveJob is patched by another mod: " + owners + " (BP-53).");
            Log.Warning("[Portable Performance] CalmFlee is off: TryGiveJob is patched by " + owners + " (BP-53).");
            return;
        }

        if (!PatchRegistry.TryClaim(target, Owner, PatchCategory.Gate))
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: JobGiver_AnimalFlee.TryGiveJob is already owned by another local patch (BP-53).");
            return;
        }

        compatibility = Compat.GetGuard(Owner, target);
        telemetrySlot = Telemetry.Register("modular.calmflee");
        depth = 0;

        var patched = new List<MethodBase>();
        try
        {
            harmony.Patch(target,
                prefix: new HarmonyMethod(typeof(CalmFleeOptimization), nameof(Prefix)),
                postfix: new HarmonyMethod(typeof(CalmFleeOptimization), nameof(Postfix)));
            patched.Add(target);
        }
        catch (Exception ex)
        {
            foreach (var t in patched)
            {
                harmony.Unpatch(t, HarmonyPatchType.Prefix, HarmonyId);
                harmony.Unpatch(t, HarmonyPatchType.Postfix, HarmonyId);
            }
            compatibility = null;
            Diagnostics.SetAdvancedStatus(Def.Key, "Off: Harmony refused the TryGiveJob hook: " + ex.Message);
            Log.Warning("[Portable Performance] CalmFlee is off: Harmony refused a hook: " + ex.Message);
            return;
        }

        installed = true;
        Diagnostics.SetAdvancedStatus(Def.Key,
            "Installed (approximate by design): calm animals skip TryGiveJob for 250t after a null result " +
            "when no danger is within 32 cells (danger refreshed every 15t). Default stays OFF (BP-53).");
        Log.Warning("[Portable Performance] CalmFlee installed (approximate, 250t quiet) (BP-53).");
    }

    private static void Reset()
    {
        installed = false;
        compatibility = null;
        depth = 0;
        quietUntil.Clear();
        dangerByMap.Clear();

        var settings = PortablePerformanceMod.Settings;
        var enabled = settings != null && settings.GetAdvanced(Def.Key, Def.DefaultOn);
        Diagnostics.SetAdvancedStatus(Def.Key,
            enabled ? "Off: not installed." : OffByDefaultReason);
    }

    private static int NowTicks() => Find.TickManager != null ? Find.TickManager.TicksGame : -1;

    private static bool IsEligible(Pawn pawn)
        => pawn.Spawned && pawn.IsAnimal && pawn.Faction == Faction.OfPlayer
           && !pawn.RaceProps.predator && !pawn.Downed && !pawn.InMentalState
           && pawn.GetLord() == null && (pawn.roping == null || !pawn.roping.IsRoped);

    private static bool IsAttackingJob(Job job)
    {
        if (job == null || job.targetA.Thing is not Pawn)
            return false;
        return job.def == JobDefOf.AttackMelee || job.def == JobDefOf.PredatorHunt
               || job.def == JobDefOf.Hunt;
    }

    private static DangerList GetDangers(Map map)
    {
        var now = NowTicks();
        if (!dangerByMap.TryGetValue(map.uniqueID, out var list))
        {
            list = new DangerList();
            dangerByMap[map.uniqueID] = list;
        }
        if (now >= 0 && now < list.Until)
            return list;

        list.Until = now + DangerRefreshTicks;
        list.Cells.Clear();
        list.RadiusSquared.Clear();
        var nearSq = NearDistance * NearDistance;

        foreach (var target in map.attackTargetsCache.TargetsHostileToColony)
        {
            var thing = target.Thing;
            if (thing == null || !thing.Spawned || thing is Pawn { Downed: true })
                continue;
            list.Cells.Add(thing.Position);
            list.RadiusSquared.Add(nearSq);
        }

        foreach (var other in map.mapPawns.AllPawnsSpawned)
        {
            if (other.Dead || other.Downed)
                continue;
            if (other.InMentalState
                || (other.RaceProps.predator && other.Faction != Faction.OfPlayer)
                || IsAttackingJob(other.CurJob))
            {
                list.Cells.Add(other.Position);
                list.RadiusSquared.Add(nearSq);
            }
        }

        return list;
    }

    private static bool IsDangerNear(Pawn pawn)
    {
        var dangers = GetDangers(pawn.Map);
        var pos = pawn.Position;
        for (var i = 0; i < dangers.Cells.Count; i++)
        {
            if ((dangers.Cells[i] - pos).LengthHorizontalSquared <= dangers.RadiusSquared[i])
                return true;
        }
        return false;
    }

    public static bool Prefix(Pawn pawn, ref Job __result, out bool __state)
    {
        __state = false;
        try
        {
            if (!installed || pawn == null || depth > 0
                || !UnityData.IsInMainThread || !GuardAllows())
            {
                Telemetry.Miss(telemetrySlot);
                return true;
            }

            var now = NowTicks();
            if (now < 0)
            {
                Telemetry.Miss(telemetrySlot);
                return true;
            }

            if (!IsEligible(pawn))
            {
                quietUntil.Remove(pawn.thingIDNumber);
                Telemetry.Miss(telemetrySlot);
                return true;
            }

            if (IsDangerNear(pawn))
            {
                quietUntil.Remove(pawn.thingIDNumber);
                Telemetry.Miss(telemetrySlot);
                return true;
            }

            if (quietUntil.TryGetValue(pawn.thingIDNumber, out var until) && now < until)
            {
                __result = null;
                Telemetry.Hit(telemetrySlot);
                return false;
            }

            __state = true;
            depth++;
            Telemetry.Miss(telemetrySlot);
            return true;
        }
        catch (Exception)
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }
    }

    public static void Postfix(Pawn pawn, Job __result, bool __state)
    {
        if (__state && depth > 0)
            depth--;
        if (!__state || pawn == null || !installed)
            return;

        try
        {
            var now = NowTicks();
            if (now < 0)
                return;
            if (__result == null)
            {
                if (quietUntil.Count > 4096)
                {
                    List<int> expired = null;
                    foreach (var kv in quietUntil)
                    {
                        if (kv.Value <= now)
                        {
                            expired ??= new List<int>();
                            expired.Add(kv.Key);
                        }
                    }
                    if (expired != null)
                    {
                        foreach (var k in expired)
                            quietUntil.Remove(k);
                    }
                }
                quietUntil[pawn.thingIDNumber] = now + QuietTicks;
            }
            else
            {
                quietUntil.Remove(pawn.thingIDNumber);
            }
        }
        catch (Exception)
        {
            // Bookkeeping only; never disturb the job result.
        }
    }

    private static bool GuardAllows()
    {
        string reason = null;
        if (compatibility != null && compatibility.Allows(out reason))
            return true;

        var status = "Off (runtime): " + (reason ?? "the CalmFlee compatibility guard could not complete.");
        if (!Diagnostics.AdvancedStatus.TryGetValue(Def.Key, out var current) || current != status)
            Diagnostics.SetAdvancedStatus(Def.Key, status);
        return false;
    }
}
