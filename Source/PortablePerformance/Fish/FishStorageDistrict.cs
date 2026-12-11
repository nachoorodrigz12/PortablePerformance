// Copyright (c) 2023 bradson
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
//
// Portable Performance adaptation for RimWorld 1.7 (BP-32,
// documentacion/04_plan/PLAN_MAESTRO.md section 2.2; auditoria Fish, gema 2). Concept and
// target selection come from Performance-Fish Hauling/StorageDistrict; the
// reimplementation below is written from the verified vanilla 1.7 IL (no
// Performance-Fish source line is copied), and the epoch/dirty self-heal,
// district tokens and skip diagnostics are original code.
//
// Evidencia verificada (1.7.5028 rev893; tmp\api-verified-game-dump-l5a.txt
// + desensamblado completo tmp\IlBodyScanTool):
//   SlotGroup: CellsList => parent.AllSlotCellsList(); Map => parent.Map;
//     Settings => parent.GetStoreSettings(); HeldThings/HeldThingsCount
//     recorren CellsList x ThingsListAt(cell) contando def.EverStorable(false).
//     Unico campo: parent. SIN FreeSlots ni StoredThingsOfDef propios en
//     RimWorld.SlotGroup NIM RimWorld.StorageSettings (solo filter,
//     priorityInt, owner): el indice es 100% texto de esta feature.
//     SIN SlotGroup.SplitOff (SplitOff es Verse.Thing.SplitOff, stacks):
//     la particion de distritos de Fish via campos inyectados (Prepatcher)
//     queda C por motor -> SKIP-DOCUMENTADO de esa pieza; aqui el indice
//     mapea el grupo entero a sus celdas vivas.
//   Escritores de celdas (reverse call-graph, Assembly-CSharp completo):
//     Notify_AddedCell <- solo Zone_Stockpile.AddCell;
//     Notify_LostCell  <- solo Zone_Stockpile.RemoveCell;
//     SetCellFor <- AddHaulDestination (bucle sobre CellsList) y
//       Notify_AddedCell; ClearCellFor <- solo Notify_LostCell;
//     AddHaulDestination <- Zone.CheckAddHaulDestination y
//       Thing.SpawnSetup (este ultimo es el camino de sync al cargar
//       partida: cada Building_Storage/Zone spawnea y registra su grupo);
//     RemoveHaulDestination <- Zone.PostDeregister y Thing.DeSpawn.
//   Escritores de cosas en celdas: ThingGrid.RegisterInCell tiene UNICO
//     llamador (ThingGrid.Register), y Register solo es llamado desde
//     Thing.set_Position, Thing.set_Rotation y Thing.SpawnSetup. O sea:
//     las cosas cambian de celda SIN Spawn/DeSpawn (set_Position), por lo
//     que el bus FishThingEvents solo NO puede mantener conteos exactos.
//     La verdad de terreno son los postfixes RegisterInCell/
//     DeregisterInCell que FishCellGridOptimizations ya instala ("una
//     infraestructura Fish existente", sin segundo dueno: esta feature no
//     reclama esos metodos, recibe la notificacion was/isPresent capturada
//     por el GridMutationState compartido).
//   StoreUtility.TryFindBestBetterStoreCellForWorker(Thing, Pawn, Map,
//     Faction, ISlotGroup, bool, IntVec3&, float&, StoragePriority&): static
//     void (dump l5a; NO publica en los metadatos de referencia: nameof no
//     compila, hay que resolverla por reflexion exacta como hara L5b).
//     Su cuerpo recorre CellsList entera con
//     IsGoodStoreCell: es el consumidor L5b (BP-33) de esta API; verificar
//     su firma aqui solo deja constancia de que L5a puede responderle.
//
// Semanticas definidas por esta feature (documentadas para L5b):
//   FreeSlots = celdas del distrito con CERO cosas EverStorable(false)
//     (mismo filtro que HeldThingsCount). NO equivale a "celda buena para
//     almacenar": una celda ocupada con stack mergeable no es libre aqui
//     pero si es valida en el Worker; L5b decide el uso.
//   StoredThingsOfDef = conteo de COSAS (stacks) por ThingDef en celdas
//     del distrito, no unidades: un merge in-place (stackCount +=) no
//     dispara Register/Deregister y NO altera el conteo de cosas; un
//     SplitOff que spawnea pieza nueva si dispara Register y cuenta.
//   Multi-celda: una cosa EverStorable en N celdas cuenta una vez por
//     celda ocupada (espeja HeldThingsCount, que itera por celda).
//   BP-33 (L5b): la entrada ademas mantiene el bounding box x/z de las
//     celdas del distrito (BoundsValid; invalido al perder la ultima celda
//     o una celda frontera, valido tras rebuild o alta sobre distrito
//     vacio). FishStoreCellSearch lo usa solo como cota inferior de
//     distancia: cota > mejor distancia actual implica que el Worker
//     vanilla no puede tocar las refs en ese distrito.
//
// Exactitud: mantenimiento incremental SOLO desde escritores verificados
// (Notify_Added/LostCell, Add/RemoveHaulDestination, notificaciones
// Register/DeregisterInCell de FishCellGridOptimizations) mas rebuild
// perezoso desde el estado vivo (CellsList + ThingsListAt) ante entrada
// ausente o marca Dirty (mutacion off-thread, inconsistencia detectada o
// token residual purgado por FishCacheGc). La sync al cargar partida no
// depende de ningun hook: entrada nueva -> primer query reconstruye desde
// el grid vivo; AddHaulDestination postfix solo calienta la entrada.
//
// Dependencia dura (precedente BP-15 sobre FishStatCache): los postfixes
// de ThingGrid solo existen si EnableFishCellItemCounts o
// EnableFishStorageBlockerGrid estan ON (defaults true). Con ambos OFF
// esta feature se auto-apaga con diagnostico visible: sin escritores de
// terreno verificados no hay indice exacto posible.
//
// Requiere FishCacheGc instalado para la red de tokens; si el bus no
// instalo, el purger queda dormido y el resto del diseno sigue exacto
// (los tokens solo agregan auto-curacion ante deregisters perdidos).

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
/// Snapshot answer of the district index for L5b (BP-33). Counts are
/// things/stacks, not units (see the file header for the exact semantics).
/// </summary>
internal readonly struct StorageDistrictStats
{
    internal readonly int Cells;
    internal readonly int FreeSlots;
    internal readonly int StoredThingCount;
    internal readonly int Epoch;
    // BP-33 (FishStoreCellSearch): axis-aligned bounds (x/z plane) of the
    // district cells, valid only when BoundsValid is set. Lower-bound
    // distance pruning reads nothing else; an invalidated bound (boundary
    // cell lost) stays invalid until the next exact rebuild.
    internal readonly bool BoundsValid;
    internal readonly int MinX;
    internal readonly int MaxX;
    internal readonly int MinZ;
    internal readonly int MaxZ;

    internal StorageDistrictStats(int cells, int freeSlots, int storedThingCount, int epoch,
        bool boundsValid, int minX, int maxX, int minZ, int maxZ)
    {
        Cells = cells;
        FreeSlots = freeSlots;
        StoredThingCount = storedThingCount;
        Epoch = epoch;
        BoundsValid = boundsValid;
        MinX = minX;
        MaxX = maxX;
        MinZ = minZ;
        MaxZ = maxZ;
    }
}

/// <summary>
/// Per-<see cref="SlotGroup"/> district index (BP-32): cells of the group,
/// free cells (zero EverStorable things) and thing counts per def, maintained
/// incrementally from the verified writers (see the file header). Queries
/// never scan the group's things unless the entry is dirty or absent, in
/// which case one rebuild from the live ThingGrid heals the entry exactly.
/// All state is main-thread only; off-thread mutations mark the affected
/// district dirty instead of corrupting counts.
/// </summary>
internal static class FishStorageDistrict
{
    private sealed class Entry
    {
        internal readonly HashSet<IntVec3> Cells = new();
        internal readonly Dictionary<IntVec3, int> CellStorableCounts = new();
        internal readonly Dictionary<ThingDef, int> StoredThingsOfDef = new();
        internal int FreeSlots;
        internal int StoredThingCount;
        internal int Epoch;
        internal bool Dirty = true;
        internal bool Rebuilding;
        // BP-33: cell bounds in the x/z plane. BoundsValid is false for an
        // empty district and after losing a boundary cell (the new extreme
        // is unknown without a rescan); Rebuild recomputes it exactly and
        // OnCellAdded only expands a valid bound or starts one from empty.
        internal bool BoundsValid;
        internal int MinX;
        internal int MaxX;
        internal int MinZ;
        internal int MaxZ;
    }

    private sealed class Token
    {
        internal SlotGroup Group;
        internal IntVec3 Cell;
    }

    /// <summary>Snapshot captured by the Notify_LostCell prefix for its postfix.</summary>
    internal struct LostCellCapture
    {
        internal bool Captured;
        internal List<Thing> StorableThings;
        internal Dictionary<ThingDef, int> DefCounts;
    }

    private sealed class DistrictPurger : IPurgeable
    {
        public void Purge(Thing thing) => PurgeThing(thing);
    }

    private static readonly DistrictPurger purger = new();

    private static ConditionalWeakTable<SlotGroup, Entry> entries = new();
    private static ConditionalWeakTable<Thing, Token> tokens = new();

    private static CompatibilityGuard compatibility;
    private static int telemetrySlot = -1;
    private static int rebuildFailures;

    internal static bool Active { get; private set; }

    internal static void Activate(CompatibilityGuard guard, int slot)
    {
        compatibility = guard;
        telemetrySlot = slot;
        // Weak registration in FishCacheGc: the static purger instance is
        // held strongly here, so the weak entry stays alive for the session
        // and Register's dedup-by-reference keeps RefreshPatches idempotent.
        FishCacheGc.Register(purger);
        Active = true;
    }

    internal static void DeactivateAndClear()
    {
        Active = false;
        compatibility = null;
        entries = new ConditionalWeakTable<SlotGroup, Entry>();
        tokens = new ConditionalWeakTable<Thing, Token>();
    }

    /// <summary>Capture gate used by FishCellGridOptimizations' mutation prefix.</summary>
    internal static bool ShouldCapture(Thing thing)
        => Active && thing != null && IsStorable(thing);

    internal static bool IsStorable(Thing thing)
        => thing != null && thing.def != null && thing.def.EverStorable(false);

    // SlotGroup.Map is an explicit IHaulDestination implementation in 1.7
    // (private final get_Map in IL: parent.Map_through_IHaulDestination), so
    // it is not reachable as group.Map in C#; go through the parent cast,
    // exactly what the vanilla getter does.
    private static Map GroupMap(SlotGroup group)
        => (group?.parent as IHaulDestination)?.Map;

    // ---- writer notifications (called from the feature hooks and from
    // FishCellGridOptimizations' Register/Deregister postfixes) ----

    internal static void OnThingCellMembershipChanged(
        Map map, Thing thing, IntVec3 cell, bool wasPresent, bool isPresent)
    {
        if (!Active || wasPresent == isPresent)
            return;

        if (!UnityData.IsInMainThread)
        {
            MarkDirtyForCell(map, cell);
            return;
        }

        if (map == null || !IsStorable(thing))
            return;

        var group = map.haulDestinationManager?.SlotGroupAt(cell);
        if (group == null)
        {
            // The thing left/entered a cell with no district: if it carried
            // a token for some district, that token is now stale history.
            if (!isPresent)
                tokens.Remove(thing);
            return;
        }

        if (!entries.TryGetValue(group, out var entry) || entry.Dirty || entry.Rebuilding)
            return; // lazy build / next-query rebuild reads the live grid

        if (!entry.Cells.Contains(cell))
        {
            // Untracked cell (e.g. added while this entry was dirty): heal
            // by rebuild instead of guessing.
            entry.Dirty = true;
            if (!isPresent)
                tokens.Remove(thing);
            return;
        }

        if (isPresent)
        {
            Adjust(entry, thing.def, cell, +1);
            var token = tokens.GetValue(thing, static _ => new Token());
            token.Group = group;
            token.Cell = cell;
        }
        else
        {
            Adjust(entry, thing.def, cell, -1);
            if (tokens.TryGetValue(thing, out var token)
                && ReferenceEquals(token.Group, group)
                && token.Cell.Equals(cell))
            {
                tokens.Remove(thing);
            }
        }
    }

    internal static void MarkDirtyForCell(Map map, IntVec3 cell)
    {
        if (!Active || map == null || !UnityData.IsInMainThread)
            return;

        var group = map.haulDestinationManager?.SlotGroupAt(cell);
        if (group != null && entries.TryGetValue(group, out var entry))
            entry.Dirty = true;
    }

    /// <summary>AddHaulDestination postfix: warm the entry from live state.</summary>
    internal static void OnGroupRegistered(SlotGroup group)
    {
        if (!Active || group == null || !UnityData.IsInMainThread)
            return;

        var entry = entries.GetValue(group, static _ => new Entry());
        Rebuild(group, entry);
    }

    /// <summary>RemoveHaulDestination postfix: drop the entry only if the manager dropped the group.</summary>
    internal static void OnGroupUnregistered(HaulDestinationManager manager, SlotGroup group)
    {
        if (group == null || manager == null)
            return;

        if (manager.AllGroupsListForReading.Contains(group))
            return;

        entries.Remove(group);
    }

    /// <summary>SlotGroup.Notify_AddedCell postfix: adopt the cell by scanning it once.</summary>
    internal static void OnCellAdded(SlotGroup group, IntVec3 cell)
    {
        if (!Active || group == null || !UnityData.IsInMainThread)
            return;

        if (!entries.TryGetValue(group, out var entry) || entry.Dirty || entry.Rebuilding)
            return;

        if (entry.Cells.Contains(cell))
        {
            entry.Dirty = true;
            return;
        }

        var map = GroupMap(group);
        if (map == null)
        {
            entry.Dirty = true;
            return;
        }

        var things = map.thingGrid.ThingsListAt(cell);
        var storableHere = 0;
        for (var i = 0; i < things.Count; i++)
        {
            var thing = things[i];
            if (!IsStorable(thing))
                continue;

            storableHere++;
            AddDefCount(entry, thing.def, +1);
            var token = tokens.GetValue(thing, static _ => new Token());
            token.Group = group;
            token.Cell = cell;
        }

        // BP-33 bounds: start fresh from an empty district, expand a valid
        // bound, never resurrect an invalidated one (rebuild owns that).
        var wasEmpty = entry.Cells.Count == 0;
        entry.Cells.Add(cell);
        if (wasEmpty)
        {
            entry.MinX = entry.MaxX = cell.x;
            entry.MinZ = entry.MaxZ = cell.z;
            entry.BoundsValid = true;
        }
        else if (entry.BoundsValid)
        {
            if (cell.x < entry.MinX) entry.MinX = cell.x;
            if (cell.x > entry.MaxX) entry.MaxX = cell.x;
            if (cell.z < entry.MinZ) entry.MinZ = cell.z;
            if (cell.z > entry.MaxZ) entry.MaxZ = cell.z;
        }

        entry.CellStorableCounts[cell] = storableHere;
        entry.StoredThingCount += storableHere;
        if (storableHere == 0)
            entry.FreeSlots++;
        entry.Epoch++;
    }

    /// <summary>SlotGroup.Notify_LostCell prefix: snapshot the cell before vanilla clears it.</summary>
    internal static LostCellCapture CaptureLostCell(SlotGroup group, IntVec3 cell)
    {
        var capture = default(LostCellCapture);
        if (!Active || group == null || !UnityData.IsInMainThread)
            return capture;

        var map = GroupMap(group);
        if (map == null)
            return capture;

        var things = map.thingGrid.ThingsListAt(cell);
        var storable = new List<Thing>();
        var defCounts = new Dictionary<ThingDef, int>();
        for (var i = 0; i < things.Count; i++)
        {
            var thing = things[i];
            if (!IsStorable(thing))
                continue;

            storable.Add(thing);
            defCounts[thing.def] = defCounts.TryGetValue(thing.def, out var count) ? count + 1 : 1;
        }

        capture.Captured = true;
        capture.StorableThings = storable;
        capture.DefCounts = defCounts;
        return capture;
    }

    /// <summary>SlotGroup.Notify_LostCell postfix: subtract the prefix snapshot.</summary>
    internal static void OnCellLost(SlotGroup group, IntVec3 cell, LostCellCapture capture)
    {
        if (!Active || group == null || !UnityData.IsInMainThread)
            return;

        if (!entries.TryGetValue(group, out var entry) || entry.Dirty || entry.Rebuilding)
            return;

        if (!capture.Captured || !entry.Cells.Contains(cell))
        {
            entry.Dirty = true;
            return;
        }

        foreach (var pair in capture.DefCounts)
            AddDefCount(entry, pair.Key, -pair.Value);

        entry.StoredThingCount -= capture.StorableThings.Count;
        if (entry.StoredThingCount < 0)
            entry.Dirty = true;

        if (capture.StorableThings.Count == 0)
            entry.FreeSlots--;

        entry.Cells.Remove(cell);
        entry.CellStorableCounts.Remove(cell);
        // BP-33 bounds: losing the last cell or any boundary cell makes the
        // stored extremes unknowable without a rescan; only Rebuild (or a
        // fresh add onto an empty district) makes the bound valid again.
        if (entry.Cells.Count == 0
            || (entry.BoundsValid
                && (cell.x == entry.MinX || cell.x == entry.MaxX
                    || cell.z == entry.MinZ || cell.z == entry.MaxZ)))
        {
            entry.BoundsValid = false;
        }

        entry.Epoch++;

        foreach (var thing in capture.StorableThings)
        {
            if (tokens.TryGetValue(thing, out var token)
                && ReferenceEquals(token.Group, group)
                && token.Cell.Equals(cell))
            {
                tokens.Remove(thing);
            }
        }
    }

    // ---- FishCacheGc purge safety net ----

    private static void PurgeThing(Thing thing)
    {
        if (!Active || thing == null)
            return;

        // Normal path: the DeregisterInCell notification already removed the
        // token (and decremented) before the bus raised DeSpawned/Destroyed,
        // so a surviving token means some writer path was missed: mark that
        // district dirty and let the next query rebuild it exactly.
        if (!tokens.TryGetValue(thing, out var token))
            return;

        tokens.Remove(thing);
        if (token.Group != null && entries.TryGetValue(token.Group, out var entry))
            entry.Dirty = true;
    }

    // ---- query API for L5b (BP-33) ----

    internal static bool TryGetStats(SlotGroup group, out StorageDistrictStats stats)
    {
        stats = default;
        if (!TryServe(group, out var entry))
            return false;

        stats = new StorageDistrictStats(
            entry.Cells.Count, entry.FreeSlots, entry.StoredThingCount, entry.Epoch,
            entry.BoundsValid, entry.MinX, entry.MaxX, entry.MinZ, entry.MaxZ);
        return true;
    }

    /// <summary>
    /// BP-33 peek: serves the stats only when the entry is already built and
    /// clean. Unlike <see cref="TryGetStats"/> it never rebuilds, never counts
    /// L5a telemetry and never writes diagnostics: the caller (the store-cell
    /// prefix) falls back to vanilla on any doubt instead of forcing a rebuild
    /// on the hot path. The compatibility guard is still consulted, because a
    /// foreign writer owner would make incremental counts untrustworthy.
    /// </summary>
    internal static bool TryPeekStats(SlotGroup group, out StorageDistrictStats stats)
    {
        stats = default;
        if (!Active || group == null || !UnityData.IsInMainThread)
            return false;

        string reason = null;
        if (compatibility == null || !compatibility.Allows(out reason))
            return false;

        if (!entries.TryGetValue(group, out var entry) || entry.Dirty || entry.Rebuilding)
            return false;

        stats = new StorageDistrictStats(
            entry.Cells.Count, entry.FreeSlots, entry.StoredThingCount, entry.Epoch,
            entry.BoundsValid, entry.MinX, entry.MaxX, entry.MinZ, entry.MaxZ);
        return true;
    }

    /// <summary>Free cells (zero EverStorable things) without scanning the group.</summary>
    internal static bool TryGetFreeSlots(SlotGroup group, out int freeSlots)
    {
        freeSlots = 0;
        if (!TryServe(group, out var entry))
            return false;

        freeSlots = entry.FreeSlots;
        return true;
    }

    /// <summary>Number of things (stacks) of a def stored in the district.</summary>
    internal static bool TryGetStoredThingCount(SlotGroup group, ThingDef def, out int count)
    {
        count = 0;
        if (def == null || !TryServe(group, out var entry))
            return false;

        count = entry.StoredThingsOfDef.TryGetValue(def, out var stored) ? stored : 0;
        return true;
    }

    private static bool TryServe(SlotGroup group, out Entry entry)
    {
        entry = null;
        if (!Active || group == null || !UnityData.IsInMainThread)
            return false;

        string reason = null;
        if (compatibility == null || !compatibility.Allows(out reason))
        {
            Diagnostics.SetAdvancedStatus(FishStorageDistrictOptimization.Def.Key,
                "Off (runtime): " + (reason ?? "the storage-district compatibility guard could not complete."));
            Telemetry.Miss(telemetrySlot);
            return false;
        }

        var served = entries.GetValue(group, static _ => new Entry());
        if (served.Rebuilding)
        {
            Telemetry.Miss(telemetrySlot);
            return false;
        }

        if (served.Dirty)
        {
            // One exact rebuild from live vanilla state, then serve.
            Telemetry.Miss(telemetrySlot);
            if (!Rebuild(group, served))
                return false;
        }
        else
        {
            Telemetry.Hit(telemetrySlot);
        }

        entry = served;
        return true;
    }

    private static bool Rebuild(SlotGroup group, Entry entry)
    {
        if (entry.Rebuilding)
            return false;

        entry.Rebuilding = true;
        try
        {
            var map = GroupMap(group);
            var cellsList = group.CellsList;
            if (map == null || cellsList == null)
            {
                entry.Dirty = true;
                return false;
            }

            var grid = map.thingGrid;
            entry.Cells.Clear();
            entry.CellStorableCounts.Clear();
            entry.StoredThingsOfDef.Clear();
            entry.StoredThingCount = 0;
            entry.FreeSlots = 0;
            entry.BoundsValid = false;
            var boundsSeen = false;
            var minX = 0;
            var maxX = 0;
            var minZ = 0;
            var maxZ = 0;

            for (var i = 0; i < cellsList.Count; i++)
            {
                var cell = cellsList[i];
                if (!entry.Cells.Add(cell))
                    continue; // defensive: duplicate cell in the live list

                // BP-33 bounds, recomputed exactly from the live cell list.
                if (!boundsSeen)
                {
                    minX = maxX = cell.x;
                    minZ = maxZ = cell.z;
                    boundsSeen = true;
                }
                else
                {
                    if (cell.x < minX) minX = cell.x;
                    if (cell.x > maxX) maxX = cell.x;
                    if (cell.z < minZ) minZ = cell.z;
                    if (cell.z > maxZ) maxZ = cell.z;
                }

                var things = grid.ThingsListAt(cell);
                var storableHere = 0;
                for (var j = 0; j < things.Count; j++)
                {
                    var thing = things[j];
                    if (!IsStorable(thing))
                        continue;

                    storableHere++;
                    AddDefCount(entry, thing.def, +1);
                }

                entry.CellStorableCounts[cell] = storableHere;
                entry.StoredThingCount += storableHere;
                if (storableHere == 0)
                    entry.FreeSlots++;
            }

            if (boundsSeen)
            {
                entry.MinX = minX;
                entry.MaxX = maxX;
                entry.MinZ = minZ;
                entry.MaxZ = maxZ;
                entry.BoundsValid = true;
            }

            // Tokens are rebuilt lazily by future register notifications and
            // by OnCellAdded scans; a missing token only loses the purge
            // safety net for that thing, never count exactness.
            entry.Dirty = false;
            entry.Epoch++;
            return true;
        }
        catch (Exception ex)
        {
            entry.Dirty = true;
            if (Interlocked.Increment(ref rebuildFailures) <= 5)
                Log.Warning("[Portable Performance] storage district rebuild failed: " + ex.Message);
            return false;
        }
        finally
        {
            entry.Rebuilding = false;
        }
    }

    private static void Adjust(Entry entry, ThingDef def, IntVec3 cell, int delta)
    {
        var before = entry.CellStorableCounts.TryGetValue(cell, out var count) ? count : 0;
        var after = before + delta;
        if (after < 0)
        {
            // Structural inconsistency: never serve guesses, heal by rebuild.
            entry.Dirty = true;
            after = 0;
        }

        entry.CellStorableCounts[cell] = after;
        if (before == 0 && after > 0)
            entry.FreeSlots--;
        else if (before > 0 && after == 0)
            entry.FreeSlots++;

        entry.StoredThingCount += delta;
        if (entry.StoredThingCount < 0)
        {
            entry.Dirty = true;
            entry.StoredThingCount = 0;
        }

        AddDefCount(entry, def, delta);
        entry.Epoch++;
    }

    private static void AddDefCount(Entry entry, ThingDef def, int delta)
    {
        if (def == null)
            return;

        var next = (entry.StoredThingsOfDef.TryGetValue(def, out var current) ? current : 0) + delta;
        if (next <= 0)
        {
            if (next < 0)
                entry.Dirty = true;
            entry.StoredThingsOfDef.Remove(def);
            return;
        }

        entry.StoredThingsOfDef[def] = next;
    }
}

/// <summary>
/// BP-32: installs the district writer hooks (SlotGroup.Notify_AddedCell /
/// Notify_LostCell, HaulDestinationManager.Add/RemoveHaulDestination) and
/// activates the incremental index fed by FishCellGridOptimizations'
/// RegisterInCell/DeregisterInCell notifications. Default ON because every
/// writer is verified exact (see the file header); self-disables with a
/// visible reason when the cell-grid dependency, a signature or a foreign
/// owner fails, leaving vanilla untouched.
/// </summary>
internal sealed class FishStorageDistrictOptimization : IAdvancedOptimization
{
    public OptimizationDef GetDef() => Def;

    internal static readonly OptimizationDef Def = new OptimizationDef
    {
        Key = "storagedistrict",
        Label = "Storage districts FreeSlots + StoredThingsOfDef  (exact)",
        Description = "Planned: index each SlotGroup district (free cells with zero EverStorable things and " +
                      "thing counts per def) maintained incrementally from the verified writers " +
                      "(SlotGroup.Notify_AddedCell/Notify_LostCell, HaulDestinationManager add/remove, and " +
                      "the ThingGrid.RegisterInCell/DeregisterInCell notifications already installed by the " +
                      "Fish cell grids), with an exact lazy rebuild from the live grid whenever an entry is " +
                      "absent or dirty. StorageSettings.FreeSlots/StoredThingsOfDef do not exist in 1.7 and " +
                      "SlotGroup.SplitOff does not exist either (district splitting via Prepatcher fields is " +
                      "closed by motor); this index replaces that piece. Requires the Fish cell item counts " +
                      "or storage blockers toggle ON (they own the ThingGrid hooks); with both OFF this " +
                      "feature disables itself instead of serving stale counts. Feeds the L5b store-cell search.",
        DefaultOn = true,
        Install = Install,
        Reset = Reset,
    };

    private const string Owner = "FishStorageDistrict";
    private const string HarmonyId = "PortablePerformance.Main";

    private static CompatibilityGuard compatibility;
    private static bool installed;
    private static bool workerSignatureVerified;

    private static void Install(Harmony harmony)
    {
        if (installed)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Installed; per-SlotGroup district index (already installed).");
            return;
        }

        var settings = PortablePerformanceMod.Settings;
        if (settings == null || (!settings.EnableFishCellItemCounts && !settings.EnableFishStorageBlockerGrid))
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: the Fish cell item counts and storage blockers toggles are both OFF. They own the " +
                "ThingGrid.RegisterInCell/DeregisterInCell hooks this index feeds from (verified sole " +
                "writers of cell membership); without them counts could go stale, so vanilla runs untouched " +
                "(SKIP-DOCUMENTADO dependency, BP-32).");
            Log.Message("[Portable Performance] Storage districts skipped: the Fish cell-grid toggles are " +
                "both OFF (SKIP-DOCUMENTADO, BP-32).");
            return;
        }

        var addedCell = StrictInstanceMethod(typeof(SlotGroup), nameof(SlotGroup.Notify_AddedCell), typeof(IntVec3));
        var lostCell = StrictInstanceMethod(typeof(SlotGroup), nameof(SlotGroup.Notify_LostCell), typeof(IntVec3));
        var addDestination = StrictInstanceMethod(
            typeof(HaulDestinationManager), nameof(HaulDestinationManager.AddHaulDestination), typeof(IHaulDestination));
        var removeDestination = StrictInstanceMethod(
            typeof(HaulDestinationManager), nameof(HaulDestinationManager.RemoveHaulDestination), typeof(IHaulDestination));

        workerSignatureVerified = WorkerSignatureExact();

        if (addedCell == null || lostCell == null || addDestination == null || removeDestination == null)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: a storage-district writer (SlotGroup.Notify_AddedCell/Notify_LostCell or " +
                "HaulDestinationManager.Add/RemoveHaulDestination) did not match the exact expected 1.7 signature.");
            Log.Warning("[Portable Performance] Storage districts are off: a writer hook did not match the " +
                "exact 1.7 signature (BP-32).");
            return;
        }

        var targets = new MethodBase[] { addedCell, lostCell, addDestination, removeDestination };
        foreach (var target in targets)
        {
            if (Compat.HasForeignOwners(target, out var reason))
            {
                Diagnostics.SetAdvancedStatus(Def.Key,
                    "Off: a storage-district writer is patched by another mod: " + reason);
                Log.Message("[Portable Performance] Storage districts are off: " +
                    target.DeclaringType?.Name + "." + target.Name + " is patched by " + reason + " (BP-32).");
                return;
            }
        }

        foreach (var target in targets)
        {
            if (!PatchRegistry.TryClaim(target, Owner, PatchCategory.Cache))
            {
                Diagnostics.SetAdvancedStatus(Def.Key,
                    "Off: a storage-district writer is already owned by another local patch.");
                return;
            }
        }

        compatibility = Compat.GetGuard(Owner, targets);
        var telemetry = Telemetry.Register("fish.storagedistrict");
        FishStorageDistrict.Activate(compatibility, telemetry);

        var patched = new List<MethodBase>();
        try
        {
            harmony.Patch(addedCell,
                postfix: new HarmonyMethod(typeof(FishStorageDistrictOptimization), nameof(AddedCellPostfix)));
            patched.Add(addedCell);
            harmony.Patch(lostCell,
                prefix: new HarmonyMethod(typeof(FishStorageDistrictOptimization), nameof(LostCellPrefix)),
                postfix: new HarmonyMethod(typeof(FishStorageDistrictOptimization), nameof(LostCellPostfix)));
            patched.Add(lostCell);
            harmony.Patch(addDestination,
                postfix: new HarmonyMethod(typeof(FishStorageDistrictOptimization), nameof(AddDestinationPostfix)));
            patched.Add(addDestination);
            harmony.Patch(removeDestination,
                postfix: new HarmonyMethod(typeof(FishStorageDistrictOptimization), nameof(RemoveDestinationPostfix)));
            patched.Add(removeDestination);
        }
        catch (Exception ex)
        {
            foreach (var target in patched)
            {
                harmony.Unpatch(target, HarmonyPatchType.Prefix, HarmonyId);
                harmony.Unpatch(target, HarmonyPatchType.Postfix, HarmonyId);
            }
            FishStorageDistrict.DeactivateAndClear();
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: Harmony refused a storage-district writer hook: " + ex.Message);
            Log.Warning("[Portable Performance] Storage districts are off: Harmony refused a hook: " + ex.Message);
            return;
        }

        installed = true;
        Diagnostics.SetAdvancedStatus(Def.Key,
            "Installed; incremental per-SlotGroup index fed by the Fish cell-grid ThingGrid hooks, exact " +
            "lazy rebuild on dirty/absent entries. StoreUtility.TryFindBestBetterStoreCellForWorker signature " +
            (workerSignatureVerified
                ? "verified exact for L5b (BP-33)."
                : "NOT verified exact - L5b will need to re-resolve it."));
    }

    private static void Reset()
    {
        installed = false;
        compatibility = null;
        FishStorageDistrict.DeactivateAndClear();
    }

    // SlotGroup.Notify_AddedCell(IntVec3) postfix.
    private static void AddedCellPostfix(SlotGroup __instance, IntVec3 __0)
    {
        if (installed)
            FishStorageDistrict.OnCellAdded(__instance, __0);
    }

    // SlotGroup.Notify_LostCell(IntVec3) prefix captures the cell snapshot;
    // postfix subtracts it after vanilla clears the group grid cell.
    private static void LostCellPrefix(
        SlotGroup __instance, IntVec3 __0, out FishStorageDistrict.LostCellCapture __state)
    {
        __state = installed
            ? FishStorageDistrict.CaptureLostCell(__instance, __0)
            : default;
    }

    private static void LostCellPostfix(
        SlotGroup __instance, IntVec3 __0, FishStorageDistrict.LostCellCapture __state)
    {
        if (installed)
            FishStorageDistrict.OnCellLost(__instance, __0, __state);
    }

    // HaulDestinationManager.AddHaulDestination(IHaulDestination) postfix.
    private static void AddDestinationPostfix(HaulDestinationManager __instance, IHaulDestination __0)
    {
        if (!installed)
            return;

        var group = (__0 as ISlotGroupParent)?.GetSlotGroup();
        if (group != null)
            FishStorageDistrict.OnGroupRegistered(group);
    }

    // HaulDestinationManager.RemoveHaulDestination(IHaulDestination) postfix.
    private static void RemoveDestinationPostfix(HaulDestinationManager __instance, IHaulDestination __0)
    {
        if (!installed)
            return;

        var group = (__0 as ISlotGroupParent)?.GetSlotGroup();
        if (group != null)
            FishStorageDistrict.OnGroupUnregistered(__instance, group);
    }

    // Exact identity only (L3 pattern): instance void method declared on the
    // exact type, parameter types reference-equal to the request. No binder
    // leniency, no assignable-type fallback.
    private static MethodInfo StrictInstanceMethod(Type declaringType, string name, params Type[] parameterTypes)
    {
        foreach (var method in declaringType.GetMethods(
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
        {
            if (method.Name != name
                || method.DeclaringType != declaringType
                || method.IsStatic
                || method.ReturnType != typeof(void))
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

    // L5b readiness probe only (nothing is patched here): the exact public
    // static worker signature consuming ISlotGroup districts.
    private static bool WorkerSignatureExact()
    {
        foreach (var method in typeof(StoreUtility).GetMethods(
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
        {
            // String literal on purpose: the worker is not declared public in
            // the reference metadata (nameof would not compile); reflection
            // below resolves it public+nonpublic exactly as L5b will need.
            if (method.Name != "TryFindBestBetterStoreCellForWorker"
                || method.DeclaringType != typeof(StoreUtility)
                || !method.IsStatic
                || method.ReturnType != typeof(void))
            {
                continue;
            }

            var parameters = method.GetParameters();
            if (parameters.Length != 9)
                continue;

            var expected = new[]
            {
                typeof(Thing), typeof(Pawn), typeof(Map), typeof(Faction),
                typeof(ISlotGroup), typeof(bool),
                typeof(IntVec3), typeof(float), typeof(StoragePriority),
            };
            var exact = true;
            for (var i = 0; i < expected.Length; i++)
            {
                var type = parameters[i].ParameterType;
                var isRef = i >= 6;
                if (isRef)
                {
                    if (!type.IsByRef || type.GetElementType() != expected[i])
                    {
                        exact = false;
                        break;
                    }
                }
                else if (type != expected[i])
                {
                    exact = false;
                    break;
                }
            }

            if (exact)
                return true;
        }

        return false;
    }
}
