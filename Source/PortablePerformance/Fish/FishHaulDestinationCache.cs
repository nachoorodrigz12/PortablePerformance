// Copyright (c) 2023 bradson
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
//
// Portable Performance adaptation for RimWorld 1.7 (BP-35,
// documentacion/04_plan/PLAN_MAESTRO.md section 2.2, lote L5c). Concept and target
// selection come from Performance-Fish Hauling/HaulDestinationManagerCache
// (GroupCountByPriority per HaulDestinationManager, recomputed on Fish's
// priority-changed events); the reimplementation below is written from the
// verified vanilla 1.7 IL (no Performance-Fish source line is copied) and
// replaces Fish's writer-event recompute (Cecil/Prepatcher hooks on
// Add/RemoveHaulDestination, already owned by BP-32 here) with stamp+epoch
// validation: an entry is served only while both manager lists keep their
// List<T>._version and no priority epoch bump intervened; otherwise it is
// rebuilt once from the live lists or not served at all.
//
// Evidencia verificada (1.7.5028 rev893; tmp\api-verified-game-dump-l5a.txt
// + desensamblado completo tmp\IlBodyScanTool, Assembly-CSharp.dll):
//   HaulDestinationManager (campos publicos readonly): map,
//     allGroupsInOrder List<SlotGroup>, allHaulDestinationsInOrder
//     List<IHaulDestination>, allHaulSourcesInOrder, groupGrid.
//   get_AllGroupsListForReading y get_AllGroupsListInPriorityOrder
//     (IL 3 instr/7 B cada uno): devuelven allGroupsInOrder tal cual — la
//     lista "en orden de prioridad" ES la de lectura, reordenada in-place
//     por los escritores. Sin snapshot ni copia en vanilla.
//   AddHaulDestination (IL 78/224 B): Contains+Add a
//     allHaulDestinationsInOrder, Sort por CompareHaulDestinationPrioritiesDescending;
//     si es ISlotGroupParent: Add del grupo a allGroupsInOrder, Sort por
//     CompareSlotGroupPrioritiesDescending y SetCellFor por celda.
//   RemoveHaulDestination (IL 77/206 B): Remove de ambas listas y limpia
//     groupGrid de sus celdas.
//   Notify_HaulDestinationChangedPriority (IL 19/70 B): reordena in-place
//     (Sort) las tres listas — destinos, grupos y fuentes.
//   StorageSettings.Priority: get retorna priorityInt (IL 3/7 B); el
//     setter existe (propiedad { get; set; } del dump) y el postfix de
//     esta feature no asume nada de su cuerpo: solo secuencia "despues de
//     cualquier set_Priority, el epoch de prioridades sube".
//   SlotGroup.Settings: parent.GetStoreSettings() (IL 4/12 B); puede ser
//     null en grupos huerfanos — una entrada con Settings null o prioridad
//     fuera de rango nunca se sirve (rebuild devuelve false).
//
// Validacion exacta por construccion (default ON):
//   Stamp por entrada = (_version de allGroupsInOrder, _version de
//   allHaulDestinationsInOrder, epoch global de prioridades). Toda mutacion
//   de pertenencia u orden de vanilla pasa por Add/Remove/Sort sobre esas
//   listas (mutaciones que suben _version; la sonda Stamps de BP-07 exige
//   el cambio en runtime o la feature ni se instala), y todo cambio de
//   valor de prioridad pasa por set_Priority o dispara
//   Notify_HaulDestinationChangedPriority (unico reordenador entre
//   llamadas, segun el call-graph verificado en L5a): ambos bumpan el
//   epoch. Frontera documentada: escrituras directas al campo publico
//   priorityInt por terceros saltan el setter (ningun camino vanilla lo
//   hace) y quedan cubiertas por el proximo bump de epoch o rebuild.
//   El epoch es global (un bump invalida perezosamente todas las entradas;
//   el rebuild es por mapa bajo demanda) y monotono entre RefreshPatches
//   (wrap de int aceptado igual que el _version de BCL en el resto del mod).
//
// Un dueno por metodo: esta feature SOLO reclama
// Notify_HaulDestinationChangedPriority y StorageSettings.set_Priority.
// Add/RemoveHaulDestination quedan de FishStorageDistrict (BP-32, owner
// "FishStorageDistrict"); aqui la pertenencia se cubre por stamps, sin
// segundo dueno ni segundo indice por SlotGroup (los conteos de distrito
// de BP-32 no se duplican: esto cuenta GRUPOS por prioridad y totales del
// manager, no cosas por celda). Sin registro en FishCacheGc: la clave es
// HaulDestinationManager (CWT; muere con el manager/mapa), sin clave Thing.
//
// API interna para consumidores futuros (L6/L7): TryGetCounts sirve el
// array de conteos por StoragePriority + totales solo con stamp+epoch
// vigentes (hit de telemetria) o tras un rebuild exacto desde las listas
// vivas (miss de telemetria); ante cualquier duda devuelve false y el
// llamante usa las listas vanilla. El array devuelto es el interno de la
// entrada: no mutarlo (un rebuild posterior lo reemplaza, no lo edita).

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
/// BP-35 exact cache: per-<see cref="HaulDestinationManager"/> counts of
/// slot groups by <see cref="StoragePriority"/> plus group/destination
/// totals, served only while the <c>List&lt;T&gt;._version</c> stamps of
/// both manager lists and the global priority epoch (bumped by
/// Notify_HaulDestinationChangedPriority and StorageSettings.Priority
/// setter) are unchanged; any mismatch rebuilds once from the live lists
/// or serves nothing. Exact by construction, hence Default ON.
/// </summary>
internal static class FishHaulDestinationCache
{
    private sealed class Entry
    {
        internal int[] GroupCountByPriority;
        internal int TotalGroups;
        internal int TotalDestinations;
        internal int GroupsVersion;
        internal int DestinationsVersion;
        internal int PriorityEpoch;
        internal bool Valid;
        internal bool Rebuilding;
    }

    private static ConditionalWeakTable<HaulDestinationManager, Entry> entries = new();
    private static CompatibilityGuard compatibility;
    private static int telemetrySlot = -1;
    private static int priorityEpoch;
    private static int rebuildFailures;

    internal static readonly int PriorityCount =
        Enum.GetValues(typeof(StoragePriority)).Length;

    internal static bool Active { get; private set; }

    internal static void Activate(CompatibilityGuard guard, int slot)
    {
        compatibility = guard;
        telemetrySlot = slot;
        Active = true;
    }

    internal static void DeactivateAndClear()
    {
        Active = false;
        compatibility = null;
        entries = new ConditionalWeakTable<HaulDestinationManager, Entry>();
        // priorityEpoch deliberately NOT reset: monotonic across
        // RefreshPatches so no stale entry can alias a future epoch.
    }

    internal static void BumpPriorityEpoch()
    {
        if (Active)
            Interlocked.Increment(ref priorityEpoch);
    }

    /// <summary>
    /// Exact counts when stamp+epoch still match (hit), or after one exact
    /// rebuild from the live lists (miss). Any doubt (off-thread, guard,
    /// null settings/priority out of range, stamps moved during the
    /// rebuild) returns false and the caller falls back to vanilla lists.
    /// The returned array is the entry's own: do not mutate it.
    /// </summary>
    internal static bool TryGetCounts(
        HaulDestinationManager manager,
        out int[] groupCountByPriority,
        out int totalGroups,
        out int totalDestinations)
    {
        groupCountByPriority = null;
        totalGroups = 0;
        totalDestinations = 0;

        if (!Active || manager == null || !UnityData.IsInMainThread || !GuardAllows())
        {
            Telemetry.Miss(telemetrySlot);
            return false;
        }

        var groups = manager.AllGroupsListForReading;
        var destinations = manager.AllHaulDestinationsListForReading;
        if (groups == null || destinations == null)
        {
            Telemetry.Miss(telemetrySlot);
            return false;
        }

        var entry = entries.GetValue(manager, static _ => new Entry());
        if (entry.Rebuilding)
        {
            Telemetry.Miss(telemetrySlot);
            return false;
        }

        var groupsVersion = Stamps.Version(groups);
        var destinationsVersion = Stamps.Version(destinations);
        var epoch = Volatile.Read(ref priorityEpoch);

        if (entry.Valid
            && entry.GroupsVersion == groupsVersion
            && entry.DestinationsVersion == destinationsVersion
            && entry.PriorityEpoch == epoch)
        {
            Telemetry.Hit(telemetrySlot);
            groupCountByPriority = entry.GroupCountByPriority;
            totalGroups = entry.TotalGroups;
            totalDestinations = entry.TotalDestinations;
            return true;
        }

        Telemetry.Miss(telemetrySlot);
        return Rebuild(manager, entry, groups, destinations,
            out groupCountByPriority, out totalGroups, out totalDestinations);
    }

    private static bool Rebuild(
        HaulDestinationManager manager, Entry entry,
        List<SlotGroup> groups, List<IHaulDestination> destinations,
        out int[] groupCountByPriority, out int totalGroups, out int totalDestinations)
    {
        groupCountByPriority = null;
        totalGroups = 0;
        totalDestinations = 0;

        if (entry.Rebuilding)
            return false;

        entry.Rebuilding = true;
        try
        {
            var startGroupsVersion = Stamps.Version(groups);
            var startDestinationsVersion = Stamps.Version(destinations);
            var startEpoch = Volatile.Read(ref priorityEpoch);

            var counts = new int[PriorityCount];
            for (var i = 0; i < groups.Count; i++)
            {
                var group = groups[i];
                var settings = group?.Settings;
                if (settings == null)
                {
                    entry.Valid = false;
                    return false;
                }

                var priority = settings.Priority;
                if ((uint)priority >= (uint)PriorityCount)
                {
                    entry.Valid = false;
                    return false;
                }

                counts[(int)priority]++;
            }

            var totalGroupsNow = groups.Count;
            var totalDestinationsNow = destinations.Count;

            // Stamps are re-read AFTER the scan: if a writer moved a list
            // or bumped the epoch mid-rebuild (single-threaded vanilla
            // cannot, but a foreign postfix interleaving could), serve
            // nothing this call; the next query rebuilds against the new
            // stamps. Never publish a half-era snapshot as exact.
            var groupsVersion = Stamps.Version(groups);
            var destinationsVersion = Stamps.Version(destinations);
            var epoch = Volatile.Read(ref priorityEpoch);
            if (groupsVersion != startGroupsVersion
                || destinationsVersion != startDestinationsVersion
                || epoch != startEpoch)
            {
                entry.Valid = false;
                return false;
            }

            if (groups.Count != totalGroupsNow || destinations.Count != totalDestinationsNow)
            {
                entry.Valid = false;
                return false;
            }

            entry.GroupCountByPriority = counts;
            entry.TotalGroups = totalGroupsNow;
            entry.TotalDestinations = totalDestinationsNow;
            entry.GroupsVersion = groupsVersion;
            entry.DestinationsVersion = destinationsVersion;
            entry.PriorityEpoch = epoch;
            entry.Valid = true;

            groupCountByPriority = counts;
            totalGroups = totalGroupsNow;
            totalDestinations = totalDestinationsNow;
            return true;
        }
        catch (Exception ex)
        {
            entry.Valid = false;
            if (Interlocked.Increment(ref rebuildFailures) <= 5)
                Log.Warning("[Portable Performance] haul destination counts rebuild failed: " + ex.Message);
            return false;
        }
        finally
        {
            entry.Rebuilding = false;
        }
    }

    private static bool GuardAllows()
    {
        string reason = null;
        if (compatibility != null && compatibility.Allows(out reason))
            return true;

        var status = "Off (runtime): " + (reason ?? "the haul-destination counts compatibility guard could not complete.");
        if (!Diagnostics.AdvancedStatus.TryGetValue(FishHaulDestinationCacheOptimization.Def.Key, out var current)
            || current != status)
        {
            Diagnostics.SetAdvancedStatus(FishHaulDestinationCacheOptimization.Def.Key, status);
        }
        return false;
    }
}

/// <summary>
/// BP-35: installs only the two priority-epoch bump hooks
/// (HaulDestinationManager.Notify_HaulDestinationChangedPriority postfix
/// and StorageSettings.Priority setter postfix) and activates the
/// stamp-validated per-manager counts index. Default ON because serving
/// is exact by construction (see the file header); any signature, stamp
/// probe or ownership failure leaves vanilla untouched with a visible
/// reason. Add/RemoveHaulDestination stay owned by BP-32.
/// </summary>
internal sealed class FishHaulDestinationCacheOptimization : IAdvancedOptimization
{
    public OptimizationDef GetDef() => Def;

    internal static readonly OptimizationDef Def = new OptimizationDef
    {
        Key = "hauldestcache",
        Label = "Haul destination counts by priority per map  (exact, versioned)",
        Description = "Caches, per map, how many storage groups sit at each StoragePriority plus the total " +
                      "group/destination counts of the HaulDestinationManager - the index Fish used to skip " +
                      "empty priority bands when searching for better storage. Exact by construction: an " +
                      "entry is served only while the List._version stamps of both manager lists and the " +
                      "priority epoch (bumped on Notify_HaulDestinationChangedPriority and on every " +
                      "StorageSettings.Priority set) are unchanged; any change rebuilds once from the live " +
                      "lists or serves nothing and vanilla runs. Add/RemoveHaulDestination stay owned by " +
                      "the Storage districts feature (BP-32); membership changes are covered by the stamps, " +
                      "with no second district index. Default ON (exact when serving; hits/misses in telemetry).",
        DefaultOn = true,
        Install = Install,
        Reset = Reset,
    };

    private const string Owner = "FishHaulDestinationCache";
    private const string HarmonyId = "PortablePerformance.Main";

    private static CompatibilityGuard compatibility;
    private static bool installed;

    private static void Install(Harmony harmony)
    {
        if (installed)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Installed; stamp+epoch-validated per-map priority counts (already installed).");
            return;
        }

        if (FishHaulDestinationCache.PriorityCount <= 0
            || Stamps.IsUnsafe<SlotGroup>()
            || Stamps.IsUnsafe<IHaulDestination>())
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: List<T>._version stamps are not trustworthy in this runtime (Stamps probe unsafe), so " +
                "versioned counts cannot be proven exact; vanilla lists run untouched (BP-35).");
            Log.Warning("[Portable Performance] Haul destination counts are off: List<T>._version stamps " +
                "did not verify in this runtime (BP-35).");
            return;
        }

        var notify = StrictInstanceMethod(
            typeof(HaulDestinationManager),
            nameof(HaulDestinationManager.Notify_HaulDestinationChangedPriority),
            typeof(void));
        var prioritySetter = StrictInstanceMethod(
            typeof(StorageSettings), "set_Priority",
            typeof(void), typeof(StoragePriority));

        if (notify == null || prioritySetter == null)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: HaulDestinationManager.Notify_HaulDestinationChangedPriority() or " +
                "StorageSettings.set_Priority(StoragePriority) did not match the exact expected 1.7 signature.");
            Log.Warning("[Portable Performance] Haul destination counts are off: an epoch-bump hook did " +
                "not match the exact 1.7 signature (BP-35).");
            return;
        }

        var targets = new MethodBase[] { notify, prioritySetter };
        foreach (var target in targets)
        {
            if (Compat.HasForeignOwners(target, out var reason))
            {
                Diagnostics.SetAdvancedStatus(Def.Key,
                    "Off: an epoch-bump target is patched by another mod: " + reason);
                Log.Warning("[Portable Performance] Haul destination counts are off: " +
                    target.DeclaringType?.Name + "." + target.Name + " is patched by " + reason + " (BP-35).");
                return;
            }
        }

        foreach (var target in targets)
        {
            if (!PatchRegistry.TryClaim(target, Owner, PatchCategory.Cache))
            {
                Diagnostics.SetAdvancedStatus(Def.Key,
                    "Off: an epoch-bump target is already owned by another local patch (BP-35).");
                return;
            }
        }

        compatibility = Compat.GetGuard(Owner, targets);
        var telemetry = Telemetry.Register("fish.hauldestcache");
        FishHaulDestinationCache.Activate(compatibility, telemetry);

        var patched = new List<MethodBase>();
        try
        {
            harmony.Patch(notify,
                postfix: new HarmonyMethod(typeof(FishHaulDestinationCacheOptimization), nameof(NotifyPostfix)));
            patched.Add(notify);
            harmony.Patch(prioritySetter,
                postfix: new HarmonyMethod(typeof(FishHaulDestinationCacheOptimization), nameof(PrioritySetPostfix)));
            patched.Add(prioritySetter);
        }
        catch (Exception ex)
        {
            foreach (var target in patched)
            {
                harmony.Unpatch(target, HarmonyPatchType.Postfix, HarmonyId);
            }
            FishHaulDestinationCache.DeactivateAndClear();
            compatibility = null;
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: Harmony refused an epoch-bump hook: " + ex.Message);
            Log.Warning("[Portable Performance] Haul destination counts are off: Harmony refused a hook: " + ex.Message);
            return;
        }

        installed = true;
        Diagnostics.SetAdvancedStatus(Def.Key,
            "Installed; per-map group counts by priority served only while both manager-list stamps and " +
            "the priority epoch (Notify_HaulDestinationChangedPriority / Priority setter) are unchanged; " +
            "any mismatch rebuilds from the live lists or falls back to vanilla.");
    }

    private static void Reset()
    {
        installed = false;
        compatibility = null;
        FishHaulDestinationCache.DeactivateAndClear();

        var settings = PortablePerformanceMod.Settings;
        Diagnostics.SetAdvancedStatus(
            Def.Key,
            settings != null && settings.GetAdvanced(Def.Key, Def.DefaultOn)
                ? "Off: not installed."
                : "Disabled in settings.");
    }

    // HaulDestinationManager.Notify_HaulDestinationChangedPriority() postfix:
    // vanilla just re-sorted the three lists; bump the global epoch so every
    // per-map entry revalidates (by stamp and epoch) on next query.
    private static void NotifyPostfix()
    {
        if (installed)
            FishHaulDestinationCache.BumpPriorityEpoch();
    }

    // StorageSettings.set_Priority(StoragePriority) postfix: any priority
    // value change (UI, presets, group propagation through the property)
    // invalidates all counts lazily via the epoch. The setter body is not
    // assumed; sequencing alone is the contract.
    private static void PrioritySetPostfix()
    {
        if (installed)
            FishHaulDestinationCache.BumpPriorityEpoch();
    }

    // Exact identity only: instance method declared on the exact type,
    // parameter types reference-equal, exact return type. No binder
    // leniency, no assignable-type fallback.
    private static MethodInfo StrictInstanceMethod(
        Type declaringType, string name, Type returnType, params Type[] parameterTypes)
    {
        foreach (var method in declaringType.GetMethods(
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
        {
            if (method.Name != name
                || method.DeclaringType != declaringType
                || method.IsStatic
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
}
