// Copyright (c) 2023 bradson
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
//
// Portable Performance adaptation for RimWorld 1.7 (BP-26,
// documentacion/04_plan/PLAN_MAESTRO.md section 1.3 A*17). Concept and target selection
// come from Performance-Fish MassUtilityCaching and its immunity-record
// caching; the reimplementation below is written from the verified
// vanilla 1.7 IL (no Performance-Fish source line is copied), and the
// validation design and skip diagnostics are original.
//
// Evidencia verificada (1.7.5028, tmp\api-verified-game-dump-l3c.txt +
// tmp\IlBodyScanTool, Assembly-CSharp.dll):
//   Verse.ImmunityHandler.ImmunityRecordExists(HediffDef): bool;
//     GetImmunityRecord(def) != null. GetImmunityRecord primero escanea
//     immunityList (List<ImmunityRecord>); si no hay registro, un hediff
//     con CurStage.makeImmuneTo que incluya el def tambien devuelve un
//     registro transitorio (no agregado a la lista). Por eso el indice
//     por immunityList SOLO puede servir el caso true-desde-lista: un
//     "false" cacheado podria quedar stale cuando un hediff cambie de
//     etapa sin mutar la lista de hediffs ni la de inmunidad, y aqui
//     nunca se sirve un false desde el indice (cae a vanilla).
//   Verse.ImmunityHandler.TryAddImmunityRecord(HediffDef, HediffDef):
//     si el def es valido y no existe registro, agrega uno nuevo a
//     immunityList. El postfix de este lote solo marca el indice como
//     sucio: la siguiente consulta reconstruye desde la lista real.
//   RimWorld.MassUtility (en 1.5 era Verse.MassUtility; en 1.7 el tipo
//     es RimWorld.MassUtility, verificado por barrido IL de metodos
//     con "Mass" en el nombre):
//     GearMass(Pawn): float estatico; suma del stat Mass de cada item
//       en apparel.WornApparel mas equipment.AllEquipmentListForReading.
//     InventoryMass(Pawn): float estatico; suma de
//       stackCount * stat Mass sobre inventory.innerContainer.
//     Fish cacheaba ambas por _version de lista + throttle temporal;
//     aqui NO hay throttle: la validacion es por snapshot exacto
//     (identidad de items en orden, mas stackCount en inventario) y
//     por la epoch de FishStatCache (SetStatBaseValue), que es quien
//     puede mover el stat Mass de un item sin mutar ninguna lista.

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using Verse;

namespace PortablePerformance;

/// <summary>
/// A*17 (plan section 1.3, BP-26): three exact sub-caches under one
/// feature.
/// 1) ImmunityRecordExists: an index of the HediffDefs present in the
///    handler's immunityList (stamp-validated via <see cref="Stamps"/>)
///    serves only the true-from-list case; every other call falls
///    through to vanilla, because the hediff-derived transient record
///    cannot be validated by list stamps alone (stage changes mutate
///    no list). TryAddImmunityRecord's postfix dirties the index.
/// 2) MassUtility.GearMass / InventoryMass: per-pawn memo validated by
///    an exact item snapshot (identity in order, plus stack counts for
///    inventory) and the FishStatCache epoch - no tick throttle. On a
///    miss the vanillaPrefix snapshot is only stored by the postfix if
///    the lists and the epoch are unchanged after the vanilla call.
/// Mass entries are purged through FishCacheGc with the pawn; the
/// immunity index dies with its handler (ConditionalWeakTable key).
/// </summary>
internal sealed class FishImmunityMassOptimization : IAdvancedOptimization
{
    public OptimizationDef GetDef() => Def;

    internal static readonly OptimizationDef Def = new OptimizationDef
    {
        Key = "fishimmunitymass",
        Label = "ImmunityRecordExists index + MassUtility gear/inventory memo  (exact)",
        Description = "Whether an immunity record exists rescanned the immunity list, and pawn gear/inventory " +
                      "mass recomputed item stats on every call. Now an exact index serves the listed-immunity " +
                      "case (everything else runs vanilla, because hediff-granted immunity cannot be validated " +
                      "by list stamps alone), TryAddImmunityRecord dirties that index, and gear/inventory mass " +
                      "are memoized per pawn validated by an exact item snapshot (identity + stack counts) plus " +
                      "the stat epoch - no tick throttle anywhere.",
        DefaultOn = true,
        Install = Install,
        Reset = Reset,
    };

    private const string Owner = "FishImmunityMass";

    private sealed class ImmunityState
    {
        internal List<ImmunityRecord> Source;
        internal int Version = -1;
        internal readonly HashSet<HediffDef> Defs = new();
    }

    private sealed class MassState
    {
        internal bool HasGear;
        internal float GearMass;
        internal Thing[] GearSnapshot;
        internal int GearEpoch;
        internal bool HasInventory;
        internal float InventoryMass;
        internal Thing[] InventoryThings;
        internal int[] InventoryCounts;
        internal int InventoryEpoch;
    }

    internal sealed class GearPending
    {
        internal int Epoch;
        internal Thing[] Snapshot;
    }

    internal sealed class InventoryPending
    {
        internal int Epoch;
        internal Thing[] Things;
        internal int[] Counts;
    }

    private sealed class MassPurger : IPurgeable
    {
        public void Purge(Thing thing)
        {
            if (thing is Pawn pawn)
                massCaches.Remove(pawn);
        }
    }

    private static readonly ConditionalWeakTable<ImmunityHandler, ImmunityState> immunityCaches = new();
    private static readonly ConditionalWeakTable<Pawn, MassState> massCaches = new();
    private static readonly MassPurger purger = new();
    private static AccessTools.FieldRef<ImmunityHandler, List<ImmunityRecord>> immunityListRef;
    private static PropertyInfo wornApparelProperty;
    private static PropertyInfo allEquipmentProperty;
    private static int telemetrySlot = -1;
    private static bool installed;

    private static bool EnabledOnMainThread() => installed && UnityData.IsInMainThread;

    private static void Install(Harmony harmony)
    {
        if (installed)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Installed; immunity index + mass memo (already installed).");
            return;
        }

        var skipped = new List<string>();

        // ---- Immunity area ----
        var exists = StrictMethod(
            typeof(ImmunityHandler), nameof(ImmunityHandler.ImmunityRecordExists),
            typeof(bool), new[] { typeof(HediffDef) });
        var tryAdd = StrictMethod(
            typeof(ImmunityHandler), nameof(ImmunityHandler.TryAddImmunityRecord),
            typeof(void), new[] { typeof(HediffDef), typeof(HediffDef) });
        var immunityListField = AccessTools.Field(typeof(ImmunityHandler), "immunityList");
        var immunityOk = exists != null && tryAdd != null
            && immunityListField != null
            && immunityListField.FieldType == typeof(List<ImmunityRecord>)
            && !immunityListField.IsStatic
            && !Stamps.IsUnsafe<ImmunityRecord>();
        string existsOwners = null, tryAddOwners = null;
        if (!immunityOk)
            skipped.Add("immunity (signature/stamp shape)");
        else if (Compat.HasForeignOwners(exists, out existsOwners)
            | Compat.HasForeignOwners(tryAdd, out tryAddOwners))
        {
            skipped.Add("immunity (patched by " + (existsOwners ?? tryAddOwners) + ")");
            immunityOk = false;
        }
        else if (!PatchRegistry.TryClaim(exists, Owner, PatchCategory.Cache)
            || !PatchRegistry.TryClaim(tryAdd, Owner, PatchCategory.Cache))
        {
            skipped.Add("immunity (owned by another local patch)");
            immunityOk = false;
        }

        // ---- Mass area ----
        var gearMass = StrictMethod(
            typeof(MassUtility), nameof(MassUtility.GearMass), typeof(float), new[] { typeof(Pawn) }, staticMethod: true);
        var inventoryMass = StrictMethod(
            typeof(MassUtility), nameof(MassUtility.InventoryMass), typeof(float), new[] { typeof(Pawn) }, staticMethod: true);
        wornApparelProperty = StrictProperty(
            typeof(Pawn_ApparelTracker), "WornApparel", typeof(List<Apparel>));
        allEquipmentProperty = StrictProperty(
            typeof(Pawn_EquipmentTracker), "AllEquipmentListForReading", typeof(List<Thing>));
        var gearOk = gearMass != null && wornApparelProperty != null && allEquipmentProperty != null;
        var inventoryOk = inventoryMass != null;
        if (!gearOk)
            skipped.Add("GearMass (signature/property shape)");
        else if (Compat.HasForeignOwners(gearMass, out var gearOwners))
        {
            skipped.Add("GearMass (patched by " + gearOwners + ")");
            gearOk = false;
        }
        else if (!PatchRegistry.TryClaim(gearMass, Owner, PatchCategory.Cache))
        {
            skipped.Add("GearMass (owned by another local patch)");
            gearOk = false;
        }

        if (!inventoryOk)
            skipped.Add("InventoryMass (signature)");
        else if (Compat.HasForeignOwners(inventoryMass, out var inventoryOwners))
        {
            skipped.Add("InventoryMass (patched by " + inventoryOwners + ")");
            inventoryOk = false;
        }
        else if (!PatchRegistry.TryClaim(inventoryMass, Owner, PatchCategory.Cache))
        {
            skipped.Add("InventoryMass (owned by another local patch)");
            inventoryOk = false;
        }

        // P1-3 (L11): la parte de masa se invalida con el epoch de
        // FishStatCache (postfix sobre SetStatBaseValue). Si ese cache no se
        // instalo (firma distinta u otro dueño Harmony), el epoch no avanza
        // durante la partida y el memo serviria valores stale: la masa cae a
        // vanilla. El indice de inmunidad no usa el epoch y se instala igual.
        if (!FishStatCache.Installed)
        {
            if (gearOk)
                skipped.Add("GearMass (FishStatCache not installed; the epoch would never advance)");
            if (inventoryOk)
                skipped.Add("InventoryMass (FishStatCache not installed; the epoch would never advance)");
            gearOk = false;
            inventoryOk = false;
        }

        if (!immunityOk && !gearOk && !inventoryOk)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: no BP-26 target matched its exact 1.7 shape (" + string.Join("; ", skipped) + ").");
            Log.Warning("[Portable Performance] no immunity/mass target resolved to the exact 1.7 signature; " +
                "vanilla runs untouched (SKIP-DOCUMENTADO, BP-26).");
            return;
        }

        telemetrySlot = Telemetry.Register("fish.immunitymass");
        installed = true;

        if (immunityOk)
        {
            immunityListRef = AccessTools.FieldRefAccess<ImmunityHandler, List<ImmunityRecord>>("immunityList");
            harmony.Patch(exists,
                prefix: new HarmonyMethod(typeof(FishImmunityMassOptimization), nameof(ImmunityRecordExistsPrefix)));
            harmony.Patch(tryAdd,
                postfix: new HarmonyMethod(typeof(FishImmunityMassOptimization), nameof(TryAddImmunityRecordPostfix)));
        }

        if (gearOk)
        {
            harmony.Patch(gearMass,
                prefix: new HarmonyMethod(typeof(FishImmunityMassOptimization), nameof(GearMassPrefix)),
                postfix: new HarmonyMethod(typeof(FishImmunityMassOptimization), nameof(GearMassPostfix)));
            FishCacheGc.Register(purger);
        }

        if (inventoryOk)
        {
            harmony.Patch(inventoryMass,
                prefix: new HarmonyMethod(typeof(FishImmunityMassOptimization), nameof(InventoryMassPrefix)),
                postfix: new HarmonyMethod(typeof(FishImmunityMassOptimization), nameof(InventoryMassPostfix)));
            FishCacheGc.Register(purger);
        }

        if (skipped.Count > 0)
        {
            Log.Message("[Portable Performance] BP-26 installed partially; skipped: " +
                string.Join("; ", skipped) + ".");
        }

        Diagnostics.SetAdvancedStatus(Def.Key,
            "Installed;" +
            (immunityOk ? " immunity index (true-from-list only, else vanilla);" : "") +
            (gearOk ? " GearMass memo by exact snapshot + stat epoch;" : "") +
            (inventoryOk ? " InventoryMass memo by exact snapshot (identity + stack counts) + stat epoch;" : "") +
            (skipped.Count > 0 ? " skipped: " + string.Join("; ", skipped) + "." : ""));
    }

    private static void Reset()
    {
        // Entries self-invalidate (immunity stamp, mass snapshot+epoch);
        // only the install latch resets.
        installed = false;
        immunityListRef = null;
        wornApparelProperty = null;
        allEquipmentProperty = null;
    }

    // ---- Immunity ----

    public static bool ImmunityRecordExistsPrefix(
        ImmunityHandler __instance, HediffDef __0, ref bool __result)
    {
        if (!EnabledOnMainThread() || __instance == null || __0 == null || immunityListRef == null)
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        var list = immunityListRef(__instance);
        if (list == null)
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        var state = immunityCaches.GetValue(__instance, static _ => new ImmunityState());
        var version = Stamps.Version(list);
        if (!ReferenceEquals(state.Source, list) || state.Version != version)
        {
            state.Defs.Clear();
            for (var i = 0; i < list.Count; i++)
            {
                var record = list[i];
                if (record != null && record.hediffDef != null)
                    state.Defs.Add(record.hediffDef);
            }

            state.Source = list;
            state.Version = Stamps.Version(list);
        }

        if (state.Defs.Contains(__0))
        {
            // Listed record => GetImmunityRecord returns non-null either
            // way (found, or transient replacement); exact.
            Telemetry.Hit(telemetrySlot);
            __result = true;
            return false;
        }

        // Not listed: vanilla may still answer true via a hediff whose
        // current stage makes immune - stage flips mutate no list, so a
        // cached false would be stale. Always fall through here.
        Telemetry.Miss(telemetrySlot);
        return true;
    }

    public static void TryAddImmunityRecordPostfix(
        ImmunityHandler __instance, HediffDef __0, HediffDef __1)
    {
        if (!installed || __instance == null)
            return;

        // A record may have been appended (list stamp will also move);
        // dirty the index so the next Exists query rebuilds from the
        // real list instead of trusting a pre-add snapshot.
        var state = immunityCaches.GetValue(__instance, static _ => new ImmunityState());
        state.Version = -1;
    }

    // ---- Mass: list accessors (shape-checked at install) ----

    private static List<Apparel> GetWornApparel(Pawn pawn)
    {
        var tracker = pawn.apparel;
        if (tracker == null || wornApparelProperty == null)
            return null;

        return wornApparelProperty.GetValue(tracker) as List<Apparel>;
    }

    private static List<Thing> GetAllEquipment(Pawn pawn)
    {
        var tracker = pawn.equipment;
        if (tracker == null || allEquipmentProperty == null)
            return null;

        return allEquipmentProperty.GetValue(tracker) as List<Thing>;
    }

    private static Thing[] BuildGearSnapshot(Pawn pawn)
    {
        var items = new List<Thing>();
        var apparel = GetWornApparel(pawn);
        if (apparel != null)
        {
            for (var i = 0; i < apparel.Count; i++)
                items.Add(apparel[i]);
        }

        var equipment = GetAllEquipment(pawn);
        if (equipment != null)
        {
            for (var i = 0; i < equipment.Count; i++)
                items.Add(equipment[i]);
        }

        return items.ToArray();
    }

    private static bool GearSnapshotMatches(Pawn pawn, Thing[] snapshot)
    {
        if (snapshot == null)
            return false;

        var index = 0;
        var apparel = GetWornApparel(pawn);
        if (apparel != null)
        {
            for (var i = 0; i < apparel.Count; i++)
            {
                if (index >= snapshot.Length || !ReferenceEquals(snapshot[index++], apparel[i]))
                    return false;
            }
        }

        var equipment = GetAllEquipment(pawn);
        if (equipment != null)
        {
            for (var i = 0; i < equipment.Count; i++)
            {
                if (index >= snapshot.Length || !ReferenceEquals(snapshot[index++], equipment[i]))
                    return false;
            }
        }

        return index == snapshot.Length;
    }

    private static bool InventorySnapshotMatches(Pawn pawn, Thing[] things, int[] counts)
    {
        if (things == null || counts == null || pawn.inventory == null)
            return false;

        var container = pawn.inventory.innerContainer;
        if (container == null || container.Count != things.Length)
            return false;

        for (var i = 0; i < things.Length; i++)
        {
            var item = container[i];
            if (!ReferenceEquals(item, things[i]) || item.stackCount != counts[i])
                return false;
        }

        return true;
    }

    private static void BuildInventorySnapshot(Pawn pawn, out Thing[] things, out int[] counts)
    {
        var container = pawn.inventory.innerContainer;
        var count = container.Count;
        things = new Thing[count];
        counts = new int[count];
        for (var i = 0; i < count; i++)
        {
            var item = container[i];
            things[i] = item;
            counts[i] = item.stackCount;
        }
    }

    public static bool GearMassPrefix(Pawn __0, ref float __result, out GearPending __state)
    {
        __state = null;
        if (!EnabledOnMainThread() || __0 == null)
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        var state = massCaches.GetValue(__0, static _ => new MassState());
        var epoch = FishStatCache.Generation;
        if (state.HasGear && state.GearEpoch == epoch && GearSnapshotMatches(__0, state.GearSnapshot))
        {
            Telemetry.Hit(telemetrySlot);
            __result = state.GearMass;
            return false;
        }

        __state = new GearPending { Epoch = epoch, Snapshot = BuildGearSnapshot(__0) };
        Telemetry.Miss(telemetrySlot);
        return true;
    }

    public static void GearMassPostfix(Pawn __0, float __result, GearPending __state)
    {
        if (__state == null || __0 == null)
            return;

        // Store only if neither the stat epoch nor the gear lists moved
        // while vanilla computed; otherwise the captured result could
        // describe a different item set than the snapshot.
        if (__state.Epoch != FishStatCache.Generation || !GearSnapshotMatches(__0, __state.Snapshot))
            return;

        var state = massCaches.GetValue(__0, static _ => new MassState());
        state.HasGear = true;
        state.GearMass = __result;
        state.GearSnapshot = __state.Snapshot;
        state.GearEpoch = __state.Epoch;
    }

    public static bool InventoryMassPrefix(Pawn __0, ref float __result, out InventoryPending __state)
    {
        __state = null;
        if (!EnabledOnMainThread() || __0 == null || __0.inventory == null
            || __0.inventory.innerContainer == null)
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        var state = massCaches.GetValue(__0, static _ => new MassState());
        var epoch = FishStatCache.Generation;
        if (state.HasInventory && state.InventoryEpoch == epoch
            && InventorySnapshotMatches(__0, state.InventoryThings, state.InventoryCounts))
        {
            Telemetry.Hit(telemetrySlot);
            __result = state.InventoryMass;
            return false;
        }

        BuildInventorySnapshot(__0, out var things, out var counts);
        __state = new InventoryPending { Epoch = epoch, Things = things, Counts = counts };
        Telemetry.Miss(telemetrySlot);
        return true;
    }

    public static void InventoryMassPostfix(Pawn __0, float __result, InventoryPending __state)
    {
        if (__state == null || __0 == null)
            return;

        if (__state.Epoch != FishStatCache.Generation
            || !InventorySnapshotMatches(__0, __state.Things, __state.Counts))
        {
            return;
        }

        var state = massCaches.GetValue(__0, static _ => new MassState());
        state.HasInventory = true;
        state.InventoryMass = __result;
        state.InventoryThings = __state.Things;
        state.InventoryCounts = __state.Counts;
        state.InventoryEpoch = __state.Epoch;
    }

    // Exact identity only: instance or static method declared on the
    // given type itself, exact return type and parameter types.
    private static MethodInfo StrictMethod(
        Type declaringType, string name, Type returnType, Type[] parameterTypes, bool staticMethod = false)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Instance | BindingFlags.Static;
        foreach (var method in declaringType.GetMethods(flags))
        {
            if (method.Name != name
                || method.DeclaringType != declaringType
                || method.IsStatic != staticMethod
                || method.IsGenericMethodDefinition
                || method.ReturnType != returnType)
            {
                continue;
            }

            var parameters = method.GetParameters();
            if (parameters.Length != parameterTypes.Length)
                continue;

            var exact = true;
            for (var i = 0; i < parameters.Length; i++)
            {
                if (parameters[i].ParameterType != parameterTypes[i])
                {
                    exact = false;
                    break;
                }
            }

            if (exact)
                return method;
        }

        return null;
    }

    // Exact identity: instance property of the exact type declared on
    // the tracker type itself, with a getter.
    private static PropertyInfo StrictProperty(Type declaringType, string name, Type propertyType)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Instance | BindingFlags.Static;
        foreach (var property in declaringType.GetProperties(flags))
        {
            if (property.Name == name
                && property.DeclaringType == declaringType
                && property.PropertyType == propertyType
                && property.GetIndexParameters().Length == 0
                && property.GetGetMethod(true) != null)
            {
                return property;
            }
        }

        return null;
    }
}
