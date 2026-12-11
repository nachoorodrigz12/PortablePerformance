// Copyright (c) 2023 bradson
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
//
// Portable Performance adaptation for RimWorld 1.7 (BP-33,
// documentacion/04_plan/PLAN_MAESTRO.md section 2.2, lote L5b). Concept and target
// selection come from Performance-Fish Hauling/StoreUtilityPrepatches;
// the reimplementation below is written from the verified vanilla 1.7 IL
// (no Performance-Fish source line is copied). It consumes the BP-32
// per-SlotGroup index (FishStorageDistrict) read-only through the
// non-rebuilding peek added for this lote.
//
// Evidencia verificada (1.7.5028 rev893; desensamblado completo de IL de
// Assembly-CSharp.dll con la herramienta temporal IlBodyScanTool en L5b;
// cuerpo y firmas re-resueltos en runtime por identidad exacta):
//   private static void StoreUtility.TryFindBestBetterStoreCellForWorker(
//       Thing t, Pawn carrier, Map map, Faction faction, ISlotGroup slotGroup,
//       bool needAccurateResult, ref IntVec3 closestSlot,
//       ref float closestDistSquared, ref StoragePriority foundPriority)
//     IL len 192. Cuerpo, en orden:
//       1. slotGroup == null -> return.
//       2. !slotGroup.Settings.AllowedToAccept(t) -> return.
//       3. origin = t.SpawnedOrAnyParentSpawned ? t.PositionHeld
//                                                : carrier.PositionHeld.
//       4. cells = slotGroup.CellsList; count = cells.Count.
//       5. if needAccurateResult:
//            scanLimit = FloorToInt(count * Rand.Range(0.005f, 0.018f))
//          else scanLimit = 0. (Unico consumo de RNG del metodo.)
//       6. Por celda en orden de CellsList: distSq = (origin-cell)
//          .LengthHorizontalSquared como float; si distSq >
//          closestDistSquared se salta IsGoodStoreCell; si la celda es
//          buena (<=: el empate reemplaza), escribe closestSlot/
//          closestDistSquared/foundPriority, y si i >= scanLimit retorna
//          ya (corte aleatorio temprano del modo accurate).
//   public static bool TryFindBestBetterStoreCellFor(...) IL len 203:
//     recorre AllGroupsListInPriorityOrder, corta el bucle si la prioridad
//     del grupo es < la mejor ya hallada o <= currentPriority, salta
//     grupos de Thing ajeno/desactivados y llama al Worker por grupo.
//     Este lote NO parchea ese bucle: el prefijo va sobre el Worker, que
//     tambien sirve a TryFindBestBetterStoreCellForIn (IL len 46).
//   IsGoodStoreCell (IL len 236) y NoStorageBlockersIn (len 201): una
//     celda ocupada con stack mergeable (CanStackWith && stackCount <
//     stackLimit) supera el chequeo de blockers. Por eso FreeSlots == 0
//     de BP-32 NO prueba "sin celda valida" y este lote nunca poda por
//     FreeSlots ni por conteos de cosas.
//
// Diseno (exacto por construccion; default ON):
//   Prefijo en el Worker que SOLO puede saltarse el cuerpo vanilla cuando
//   se prueban a la vez: hilo principal, storagedistrict activo, entrada
//   BP-32 presente y no-Dirty (peek sin rebuild), y una de estas dos
//   pruebas sobre refs sin tocar:
//     a) distrito vacio (Cells == 0): el bucle vanilla tiene cero vueltas.
//     b) bounding box x/z valido (BP-33 en FishStorageDistrict) con
//        cota inferior de distancia al origen > closestDistSquared de
//        entrada: toda celda cumple distSq >= cota > mejor actual, y la
//        mejor tal solo decrece dentro del Worker, asi que vanilla
//        jamas llamaria a IsGoodStoreCell ni escribiria las refs.
//   En ambos casos el prefijo reproduce los efectos observables previos
//   al bucle exactamente una vez, igual que vanilla: evalua
//   Settings.AllowedToAccept(t) una sola vez (si es false, vanilla
//   retorna ahi mismo) y, solo si es true y needAccurateResult, consume
//   el mismo Rand.Range(0.005f, 0.018f) una vez. Mismas celda y
//   prioridad elegidas, misma corriente de RNG, mismo contrato de
//   excepciones ante argumentos invalidos (t/carrier/settings/map
//   dudosos caen a vanilla sin tocar nada). En el resto de casos el
//   prefijo retorna true y vanilla corre intacta una sola vez: nunca se
//   invoca el Worker dos veces por consulta ni se compara contra el.
//   Telemetria propia hits (poda probada) / misses (vanilla manda).
//   FishCacheGc: no aplica registro nuevo; esta feature no guarda estado
//   por Thing, solo lee el indice BP-32 (CWT por SlotGroup con su purger
//   ya registrado en L5a, que marca Dirty lo que un deregister omita).
//
// Dependencia dura: el indice BP-32 (toggle storagedistrict). Si esta
// apagado o su instalacion fallo, el peek siempre responde false y el
// prefijo es un no-op permanente (miss por llamada, vanilla intacta).

using System;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace PortablePerformance;

/// <summary>
/// BP-33: exact district pruning prefix for
/// <c>StoreUtility.TryFindBestBetterStoreCellForWorker</c> (private static
/// void, 9 parameters). Skips the vanilla body only when the BP-32 index is
/// complete and clean and proves the district cannot change the call's
/// <c>ref</c> outputs (empty district, or every cell farther than the current
/// best by horizontal distance). FreeSlots is never used as a prune reason:
/// an occupied cell with a mergeable stack can be a valid store cell.
/// </summary>
internal sealed class FishStoreCellSearchOptimization : IAdvancedOptimization
{
    public OptimizationDef GetDef() => Def;

    internal static readonly OptimizationDef Def = new OptimizationDef
    {
        Key = "storecellsearch",
        Label = "Store-cell search district prune  (exact)",
        Description = "Planned: accelerate TryFindBestBetterStoreCellForWorker with the BP-32 district index. " +
                      "Only skips a district when its clean (non-dirty) BP-32 entry proves the vanilla worker " +
                      "cannot change the chosen cell/priority: the district has no cells, or its x/z bounding " +
                      "box proves every cell is farther (horizontal squared distance) than the best distance " +
                      "already found. The prefix reproduces vanilla's pre-loop effects exactly once " +
                      "(AllowedToAccept, and the same Rand.Range call when an accurate result was requested), " +
                      "so the chosen cell, priority and RNG stream match vanilla; everything else runs vanilla " +
                      "untouched. Never prunes by FreeSlots: a cell holding a mergeable stack can be a valid " +
                      "store cell. Requires the Storage districts toggle (BP-32) ON. Default ON (exact by " +
                      "construction; hits/misses in telemetry).",
        DefaultOn = true,
        Install = Install,
        Reset = Reset,
    };

    private const string Owner = "FishStoreCellSearch";
    private const string HarmonyId = "PortablePerformance.Main";

    private static CompatibilityGuard compatibility;
    private static int telemetrySlot = -1;
    private static bool installed;

    private static void Install(Harmony harmony)
    {
        if (installed)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Installed; Worker prefix prunes only districts proven empty/too-far by the BP-32 index " +
                "(already installed).");
            return;
        }

        var settings = PortablePerformanceMod.Settings;
        if (settings == null
            || !settings.GetAdvanced(FishStorageDistrictOptimization.Def.Key,
                FishStorageDistrictOptimization.Def.DefaultOn))
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: the Storage districts toggle (BP-32, storagedistrict) is OFF. This search reads that " +
                "index; without it there is no complete clean entry to prove a district cannot win, so " +
                "vanilla runs untouched (SKIP-DOCUMENTADO dependency, BP-33).");
            Log.Warning("[Portable Performance] Store-cell search skipped: the Storage districts toggle " +
                "(BP-32) is OFF (SKIP-DOCUMENTADO, BP-33).");
            return;
        }

        var worker = ResolveWorkerExact();
        if (worker == null)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: StoreUtility.TryFindBestBetterStoreCellForWorker did not match the exact 1.7 signature " +
                "(SKIP-DOCUMENTADO, BP-33).");
            Log.Warning("[Portable Performance] Store-cell search is off: the private Worker signature did " +
                "not match the exact 1.7 shape (BP-33).");
            return;
        }

        if (Compat.HasForeignOwners(worker, out var reason))
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: TryFindBestBetterStoreCellForWorker is patched by another mod: " + reason);
            Log.Warning("[Portable Performance] Store-cell search is off: " +
                worker.DeclaringType?.Name + "." + worker.Name + " is patched by " + reason + " (BP-33).");
            return;
        }

        if (!PatchRegistry.TryClaim(worker, Owner, PatchCategory.Filter))
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: TryFindBestBetterStoreCellForWorker is already owned by another local patch.");
            return;
        }

        compatibility = Compat.GetGuard(Owner, worker);
        telemetrySlot = Telemetry.Register("fish.storecellsearch");

        try
        {
            harmony.Patch(worker,
                prefix: new HarmonyMethod(typeof(FishStoreCellSearchOptimization), nameof(WorkerPrefix)));
        }
        catch (Exception ex)
        {
            harmony.Unpatch(worker, HarmonyPatchType.Prefix, HarmonyId);
            compatibility = null;
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: Harmony refused the Worker prefix hook: " + ex.Message);
            Log.Warning("[Portable Performance] Store-cell search is off: Harmony refused a hook: " + ex.Message);
            return;
        }

        installed = true;
        Diagnostics.SetAdvancedStatus(Def.Key,
            "Installed; Worker prefix skips only districts the clean BP-32 index proves empty or entirely " +
            "farther than the current best (same cell/priority/RNG as vanilla; FreeSlots never prunes). " +
            "Requires the BP-32 index active at runtime; every doubt falls through to vanilla.");
    }

    private static void Reset()
    {
        installed = false;
        compatibility = null;
    }

    // StoreUtility.TryFindBestBetterStoreCellForWorker prefix. Returns false
    // (skip vanilla, refs untouched) only on a proven no-op district; every
    // doubt returns true and vanilla runs exactly once, untouched.
    private static bool WorkerPrefix(
        Thing t, Pawn carrier, Map map, Faction faction, ISlotGroup slotGroup,
        bool needAccurateResult, ref IntVec3 closestSlot,
        ref float closestDistSquared, ref StoragePriority foundPriority)
    {
        if (!installed)
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        try
        {
            if (t == null || map == null || slotGroup == null || !UnityData.IsInMainThread
                || slotGroup is not SlotGroup group
                || compatibility == null || !compatibility.Allows(out _))
            {
                Telemetry.Miss(telemetrySlot);
                return true;
            }

            if (!FishStorageDistrict.TryPeekStats(group, out var stats))
            {
                Telemetry.Miss(telemetrySlot);
                return true;
            }

            var settings = group.Settings;
            if (settings == null)
            {
                Telemetry.Miss(telemetrySlot);
                return true;
            }

            var spawned = t.SpawnedOrAnyParentSpawned;
            if (!spawned && carrier == null)
            {
                // Vanilla would evaluate carrier.PositionHeld (and throw)
                // after AllowedToAccept; keep that contract by falling through.
                Telemetry.Miss(telemetrySlot);
                return true;
            }

            if (stats.Cells == 0)
            {
                // Proven no-op: the vanilla loop has zero iterations.
            }
            else if (stats.BoundsValid)
            {
                var origin = spawned ? t.PositionHeld : carrier.PositionHeld;
                long dx = origin.x < stats.MinX ? (long)stats.MinX - origin.x
                    : origin.x > stats.MaxX ? (long)origin.x - stats.MaxX
                    : 0;
                long dz = origin.z < stats.MinZ ? (long)stats.MinZ - origin.z
                    : origin.z > stats.MaxZ ? (long)origin.z - stats.MaxZ
                    : 0;
                // Float conversion is monotone, so lowerBoundSq > current
                // best implies every cell's distSq (float) is too: vanilla
                // would skip IsGoodStoreCell for all of them and return
                // with the refs untouched. Equality falls through (a tied
                // cell replaces the best in vanilla, so it must run).
                var lowerBoundSq = (float)(dx * dx + dz * dz);
                if (!(lowerBoundSq > closestDistSquared))
                {
                    Telemetry.Miss(telemetrySlot);
                    return true;
                }
            }
            else
            {
                Telemetry.Miss(telemetrySlot);
                return true;
            }

            // Proven no-op district: reproduce vanilla's pre-loop observable
            // effects exactly once. AllowedToAccept false means vanilla
            // returns right there; true means it would consume one
            // Rand.Range when an accurate result was requested (its result
            // only picks the early-exit scan limit, which cannot matter
            // when no cell can be taken).
            if (!settings.AllowedToAccept(t))
            {
                Telemetry.Hit(telemetrySlot);
                return false;
            }

            if (needAccurateResult)
                Rand.Range(0.005f, 0.018f);

            Telemetry.Hit(telemetrySlot);
            return false;
        }
        catch (Exception)
        {
            // Any surprise (getter, guard, filter): vanilla reproduces its
            // own behavior from the true entry point, untouched.
            Telemetry.Miss(telemetrySlot);
            return true;
        }
    }

    // Exact identity only: AccessTools.Method resolves the private worker by
    // the requested ByRef parameter types, then the shape check demands
    // reference-equal parameter/return types. No binder leniency, no
    // assignable-type fallback. The name is a string literal on purpose:
    // the worker is not public in the reference metadata, so nameof would
    // not compile (same resolution L5a verified for BP-32).
    private static MethodInfo ResolveWorkerExact()
    {
        MethodInfo method;
        try
        {
            method = AccessTools.Method(
                typeof(StoreUtility),
                "TryFindBestBetterStoreCellForWorker",
                new[]
                {
                    typeof(Thing), typeof(Pawn), typeof(Map), typeof(Faction),
                    typeof(ISlotGroup), typeof(bool),
                    typeof(IntVec3).MakeByRefType(), typeof(float).MakeByRefType(),
                    typeof(StoragePriority).MakeByRefType(),
                });
        }
        catch (Exception)
        {
            return null;
        }

        if (method == null
            || method.Name != "TryFindBestBetterStoreCellForWorker"
            || method.DeclaringType != typeof(StoreUtility)
            || !method.IsStatic
            || method.IsGenericMethodDefinition
            || method.ReturnType != typeof(void))
        {
            return null;
        }

        var parameters = method.GetParameters();
        if (parameters.Length != 9)
            return null;

        var expected = new[]
        {
            typeof(Thing), typeof(Pawn), typeof(Map), typeof(Faction),
            typeof(ISlotGroup), typeof(bool),
            typeof(IntVec3), typeof(float), typeof(StoragePriority),
        };
        for (var i = 0; i < expected.Length; i++)
        {
            var type = parameters[i].ParameterType;
            if (i >= 6)
            {
                if (!type.IsByRef || type.GetElementType() != expected[i])
                    return null;
            }
            else if (type != expected[i])
            {
                return null;
            }
        }

        return method;
    }
}
