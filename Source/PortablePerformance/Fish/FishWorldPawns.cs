// Copyright (c) 2023 bradson
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
//
// Portable Performance adaptation for RimWorld 1.7 (BP-17,
// documentacion/04_plan/PLAN_MAESTRO.md section 1.3 A*08). Concept and target selection
// come from Performance-Fish WorldPawns versioning; the reimplementation
// below is written from the verified vanilla 1.7 IL (no Performance-Fish
// source line is copied), and the stamp validation and skip diagnostics
// are original code. Core/Stamps.cs gains the HashSet<T>._version reader
// with its own probe (same pattern as the List<T> reader, BP-07).
//
// Evidencia verificada (1.7.5028): WorldPawns.AllPawnsAlive y
// AllPawnsAliveOrDead devuelven buffers reutilizados
// (allPawnsAliveResult / allPawnsAliveOrDeadResult) reconstruidos con
// Clear + AddRange en cada llamada. Fuentes: pawnsAlive y pawnsMothballed
// (List<Pawn>) y pawnsDead (HashSet<Pawn>). Si ninguno de los tres stamps
// se movio, el buffer vanilla ya contiene exactamente el resultado y el
// prefijo lo sirve sin reconstruirlo; el postfijo refresca los stamps
// tras cada reconstruccion vanilla.
//
// BP-37 (L6, evidencia tmp\api-verified-game-dump-l6.txt +
// tmp\IlBodyScanTool, cuerpos completos 1.7.5028):
//   WorldPawns.Contains(Pawn) (43 B): pawnsAlive.Contains(p) ||
//     pawnsMothballed.Contains(p) || pawnsDead.Contains(p). El resultado
//     depende SOLO de las tres fuentes; un snapshot HashSet<Pawn> de la
//     union, revalidado por los tres stamps en cada llamada (mas fuerte
//     que el versionado por tick de Fish: sin ventana stale), lo sirve
//     en O(1) en vez del List.Contains lineal (GetSituation paga esto
//     por pawn: O(n) por llamada, O(n^2) en GetPawnsBySituationCount).
//   NO se memoizan GetSituation/GetPawnsBySituationCount/GetPawnsBySituation:
//     GetSituation (124 B) lee ademas Dead/Destroyed, lider de faccion,
//     wasLeftBehindStartingPawn, secuestrado, caravan member, reserva
//     de quest, prestado por faccion, transport pod, ForSaleBySettlement
//     y teleporting; ninguno de esos inputs queda cubierto por los tres
//     stamps (p. ej. un cambio de lider o una reserva de quest no mutan
//     ninguna fuente) y GetPawnsBySituation es un Where perezoso de LINQ.
//     Esas rutas quedan vanilla; su coste de membresia baja via Contains.

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld.Planet;
using Verse;

namespace PortablePerformance;

/// <summary>
/// A*08 (plan section 1.3, BP-17): skips the Clear+AddRange rebuild of
/// <c>WorldPawns.AllPawnsAlive</c> / <c>AllPawnsAliveOrDead</c> when the
/// three source stamps (<c>pawnsAlive</c>, <c>pawnsMothballed</c> list
/// versions and the <c>pawnsDead</c> hash-set version, all via
/// <see cref="Stamps"/>) are unchanged since the last vanilla rebuild.
/// The prefix then serves the reused vanilla result buffer itself (same
/// reference vanilla would return, count-checked against the stored
/// snapshot); the postfix records the fresh stamps and result count. An
/// Evaluating flag per getter covers re-entry during a rebuild. Both
/// getters validate all three stamps, so a dead-pawn change also
/// refreshes the alive-only entry: conservative, never stale.
///
/// If either stamp probe (List&lt;Pawn&gt; or HashSet&lt;Pawn&gt;) reports
/// unsafe on this runtime, the feature documents the skip and vanilla
/// rebuilds on every call, untouched.
/// </summary>
internal sealed class WorldPawnsSnapshotOptimization : IAdvancedOptimization
{
    public OptimizationDef GetDef() => Def;

    internal static readonly OptimizationDef Def = new OptimizationDef
    {
        Key = "worldpawns",
        Label = "WorldPawns.AllPawnsAlive(OrDead) snapshot  (exact)",
        Description = "WorldPawns.AllPawnsAlive and AllPawnsAliveOrDead rebuild their reused result buffers " +
                      "(Clear + AddRange) on every call. When the pawn source lists/set are unchanged (version " +
                      "stamps on pawnsAlive, pawnsMothballed and pawnsDead), the already-built buffer is served " +
                      "directly. Exact: any source mutation refreshes the snapshot on the next call.",
        DefaultOn = true,
        Install = Install,
        Reset = Reset,
    };

    private const string Owner = "FishWorldPawns";

    private enum Kind
    {
        Alive,
        AliveOrDead,
    }

    private sealed class KindEntry
    {
        internal bool Valid;
        internal bool Evaluating;
        internal int AliveVersion;
        internal int MothballedVersion;
        internal int DeadVersion;
        internal int ResultCount;
    }

    private sealed class Entry
    {
        internal readonly KindEntry Alive = new KindEntry();
        internal readonly KindEntry AliveOrDead = new KindEntry();
    }

    private static readonly ConditionalWeakTable<WorldPawns, Entry> caches = new();
    private static AccessTools.FieldRef<WorldPawns, List<Pawn>> pawnsAliveField;
    private static AccessTools.FieldRef<WorldPawns, List<Pawn>> pawnsMothballedField;
    private static AccessTools.FieldRef<WorldPawns, HashSet<Pawn>> pawnsDeadField;
    private static AccessTools.FieldRef<WorldPawns, List<Pawn>> allPawnsAliveResultField;
    private static AccessTools.FieldRef<WorldPawns, List<Pawn>> allPawnsAliveOrDeadResultField;
    private static int telemetrySlot = -1;
    private static bool installed;

    private static void Install(Harmony harmony)
    {
        if (installed)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Installed; stamp-validated snapshot over pawnsAlive/pawnsMothballed/pawnsDead (already installed).");
            return;
        }

        var aliveGetter = StrictGetter(nameof(WorldPawns.AllPawnsAlive));
        var aliveOrDeadGetter = StrictGetter(nameof(WorldPawns.AllPawnsAliveOrDead));
        if (aliveGetter == null || aliveOrDeadGetter == null)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: WorldPawns.AllPawnsAlive or AllPawnsAliveOrDead did not match the exact expected 1.7 signature.");
            return;
        }

        if (!FieldIsExact("pawnsAlive", typeof(List<Pawn>))
            || !FieldIsExact("pawnsMothballed", typeof(List<Pawn>))
            || !FieldIsExact("pawnsDead", typeof(HashSet<Pawn>))
            || !FieldIsExact("allPawnsAliveResult", typeof(List<Pawn>))
            || !FieldIsExact("allPawnsAliveOrDeadResult", typeof(List<Pawn>)))
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: a WorldPawns source/result field did not match the exact expected 1.7 type.");
            return;
        }

        // BP-07/BP-17: stamps are List<Pawn>._version (x2) and
        // HashSet<Pawn>._version; an unsafe probe on this runtime means
        // vanilla fallback, never a stale serve.
        if (Stamps.IsUnsafe<Pawn>() || Stamps.HashSetIsUnsafe<Pawn>())
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: a pawn source stamp did not change on mutation in the Stamps probe; vanilla fallback.");
            return;
        }

        if (Compat.HasForeignOwners(aliveGetter, out var reason)
            || Compat.HasForeignOwners(aliveOrDeadGetter, out reason))
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: a WorldPawns getter is patched by another mod: " + reason);
            return;
        }

        if (!PatchRegistry.TryClaim(aliveGetter, Owner, PatchCategory.Cache)
            || !PatchRegistry.TryClaim(aliveOrDeadGetter, Owner, PatchCategory.Cache))
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: a WorldPawns getter is already owned by another local patch.");
            return;
        }

        pawnsAliveField = AccessTools.FieldRefAccess<WorldPawns, List<Pawn>>("pawnsAlive");
        pawnsMothballedField = AccessTools.FieldRefAccess<WorldPawns, List<Pawn>>("pawnsMothballed");
        pawnsDeadField = AccessTools.FieldRefAccess<WorldPawns, HashSet<Pawn>>("pawnsDead");
        allPawnsAliveResultField = AccessTools.FieldRefAccess<WorldPawns, List<Pawn>>("allPawnsAliveResult");
        allPawnsAliveOrDeadResultField = AccessTools.FieldRefAccess<WorldPawns, List<Pawn>>("allPawnsAliveOrDeadResult");
        telemetrySlot = Telemetry.Register("fish.worldpawns");
        harmony.Patch(aliveGetter,
            prefix: new HarmonyMethod(typeof(WorldPawnsSnapshotOptimization), nameof(AlivePrefix)),
            postfix: new HarmonyMethod(typeof(WorldPawnsSnapshotOptimization), nameof(AlivePostfix)));
        harmony.Patch(aliveOrDeadGetter,
            prefix: new HarmonyMethod(typeof(WorldPawnsSnapshotOptimization), nameof(AliveOrDeadPrefix)),
            postfix: new HarmonyMethod(typeof(WorldPawnsSnapshotOptimization), nameof(AliveOrDeadPostfix)));
        installed = true;
        Diagnostics.SetAdvancedStatus(Def.Key,
            "Installed; stamp-validated snapshot over pawnsAlive/pawnsMothballed/pawnsDead.");
    }

    private static void Reset()
    {
        // Entries self-invalidate against the three stamps; only the
        // install latch resets so the next InstallAll re-patches after
        // UnpatchAll.
        installed = false;
    }

    private static bool AlivePrefix(WorldPawns __instance, ref List<Pawn> __result, out bool __state)
        => TryServe(__instance, Kind.Alive, ref __result, out __state);

    private static void AlivePostfix(WorldPawns __instance, List<Pawn> __result, bool __state)
        => Store(Kind.Alive, __instance, __result, __state);

    private static bool AliveOrDeadPrefix(WorldPawns __instance, ref List<Pawn> __result, out bool __state)
        => TryServe(__instance, Kind.AliveOrDead, ref __result, out __state);

    private static void AliveOrDeadPostfix(WorldPawns __instance, List<Pawn> __result, bool __state)
        => Store(Kind.AliveOrDead, __instance, __result, __state);

    private static bool TryServe(WorldPawns instance, Kind kind, ref List<Pawn> result, out bool state)
    {
        state = false;
        if (!installed || instance == null || !UnityData.IsInMainThread)
            return true;

        var entry = caches.GetValue(instance, static _ => new Entry());
        var kindEntry = kind == Kind.Alive ? entry.Alive : entry.AliveOrDead;
        if (kindEntry.Evaluating)
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        if (!CurrentStamps(instance, out var aliveVersion, out var mothballedVersion, out var deadVersion))
            return true;

        if (kindEntry.Valid
            && kindEntry.AliveVersion == aliveVersion
            && kindEntry.MothballedVersion == mothballedVersion
            && kindEntry.DeadVersion == deadVersion)
        {
            var buffer = kind == Kind.Alive
                ? allPawnsAliveResultField(instance)
                : allPawnsAliveOrDeadResultField(instance);
            if (buffer != null && buffer.Count == kindEntry.ResultCount)
            {
                Telemetry.Hit(telemetrySlot);
                result = buffer;
                return false;
            }
        }

        kindEntry.Evaluating = true;
        state = true;
        Telemetry.Miss(telemetrySlot);
        return true;
    }

    private static void Store(Kind kind, WorldPawns instance, List<Pawn> result, bool state)
    {
        if (!state || instance == null || result == null)
            return;

        var entry = caches.GetValue(instance, static _ => new Entry());
        var kindEntry = kind == Kind.Alive ? entry.Alive : entry.AliveOrDead;
        kindEntry.Evaluating = false;
        if (CurrentStamps(instance, out var aliveVersion, out var mothballedVersion, out var deadVersion))
        {
            kindEntry.AliveVersion = aliveVersion;
            kindEntry.MothballedVersion = mothballedVersion;
            kindEntry.DeadVersion = deadVersion;
            kindEntry.ResultCount = result.Count;
            kindEntry.Valid = true;
        }
    }

    private static bool CurrentStamps(
        WorldPawns instance, out int aliveVersion, out int mothballedVersion, out int deadVersion)
    {
        aliveVersion = 0;
        mothballedVersion = 0;
        deadVersion = 0;
        var alive = pawnsAliveField(instance);
        var mothballed = pawnsMothballedField(instance);
        var dead = pawnsDeadField(instance);
        if (alive == null || mothballed == null || dead == null)
            return false;

        aliveVersion = Stamps.Version(alive);
        mothballedVersion = Stamps.Version(mothballed);
        deadVersion = Stamps.HashSetVersion(dead);
        return true;
    }

    // Exact identity only: instance getter declared on WorldPawns itself,
    // returning List<Pawn> with no parameters.
    private static MethodInfo StrictGetter(string propertyName)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Instance | BindingFlags.Static;
        foreach (var method in typeof(WorldPawns).GetMethods(flags))
        {
            if (method.Name != "get_" + propertyName
                || method.DeclaringType != typeof(WorldPawns)
                || method.IsStatic
                || method.ReturnType != typeof(List<Pawn>)
                || method.GetParameters().Length != 0)
            {
                continue;
            }

            return method;
        }

        return null;
    }

    private static bool FieldIsExact(string name, Type fieldType)
    {
        var field = AccessTools.Field(typeof(WorldPawns), name);
        return field != null && field.FieldType == fieldType;
    }
}

/// <summary>
/// BP-37 (plan section 2.2): <c>WorldPawns.Contains(Pawn)</c> answered
/// from a stamp-validated membership snapshot. Vanilla checks
/// <c>pawnsAlive.Contains</c> (linear List scan), then
/// <c>pawnsMothballed.Contains</c>, then <c>pawnsDead.Contains</c> on
/// every call; <c>GetSituation</c> pays that per pawn. The snapshot is
/// the union of the three sources in a HashSet (default comparer, same
/// as the vanilla <c>pawnsDead</c> set), rebuilt only when any of the
/// three source stamps (<see cref="Stamps"/> list versions + dead-set
/// version) moved since the last build, and revalidated before every
/// serve: membership is fully determined by the three sources, so a
/// stamps match is exact with no tick window. A null pawn argument
/// always falls back to vanilla. GetSituation and the by-situation
/// queries stay vanilla (extra inputs beyond the three sources; see
/// file header). Auto-off if another mod patches Contains.
/// </summary>
internal sealed class WorldPawnsContainsOptimization : IAdvancedOptimization
{
    public OptimizationDef GetDef() => Def;

    internal static readonly OptimizationDef Def = new OptimizationDef
    {
        Key = "worldpawnscontains",
        Label = "WorldPawns.Contains membership snapshot  (exact)",
        Description = "WorldPawns.Contains linearly scans pawnsAlive and pawnsMothballed on every call, and " +
                      "GetSituation pays that per pawn. Now a HashSet snapshot of the union of the three pawn " +
                      "sources (alive, mothballed, dead) answers in O(1), revalidated against all three source " +
                      "version stamps before every serve and rebuilt only when one moved. Exact: membership is " +
                      "fully determined by those sources. Tick-window versioning is deliberately NOT used (the " +
                      "stamp check is stronger and has no stale window). GetSituation stays vanilla.",
        DefaultOn = true,
        Install = Install,
        Reset = Reset,
    };

    private const string Owner = "FishWorldPawnsContains";

    private sealed class ContainsEntry
    {
        internal bool Valid;
        internal bool Building;
        internal int AliveVersion;
        internal int MothballedVersion;
        internal int DeadVersion;
        internal readonly HashSet<Pawn> Members = new HashSet<Pawn>();
    }

    private static readonly ConditionalWeakTable<WorldPawns, ContainsEntry> caches = new();
    private static AccessTools.FieldRef<WorldPawns, List<Pawn>> pawnsAliveField;
    private static AccessTools.FieldRef<WorldPawns, List<Pawn>> pawnsMothballedField;
    private static AccessTools.FieldRef<WorldPawns, HashSet<Pawn>> pawnsDeadField;
    private static int telemetrySlot = -1;
    private static bool installed;

    private static void Install(Harmony harmony)
    {
        if (installed)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Installed; stamp-validated Contains snapshot over pawnsAlive/pawnsMothballed/pawnsDead (already installed).");
            return;
        }

        var contains = StrictContains();
        if (contains == null)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: WorldPawns.Contains(Pawn) did not match the exact expected 1.7 signature (SKIP-DOCUMENTADO, BP-37).");
            Log.Warning("[Portable Performance] WorldPawns.Contains did not resolve to the exact 1.7 signature; " +
                "membership stays vanilla (SKIP-DOCUMENTADO, BP-37).");
            return;
        }

        if (!FieldIsExact("pawnsAlive", typeof(List<Pawn>))
            || !FieldIsExact("pawnsMothballed", typeof(List<Pawn>))
            || !FieldIsExact("pawnsDead", typeof(HashSet<Pawn>)))
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: a WorldPawns source field did not match the exact expected 1.7 type (SKIP-DOCUMENTADO, BP-37).");
            return;
        }

        // Same stamp contract as BP-17: unsafe probe => vanilla fallback.
        if (Stamps.IsUnsafe<Pawn>() || Stamps.HashSetIsUnsafe<Pawn>())
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: a pawn source stamp did not change on mutation in the Stamps probe; vanilla fallback (BP-37).");
            return;
        }

        if (Compat.HasForeignOwners(contains, out var reason))
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: WorldPawns.Contains is patched by another mod: " + reason +
                "; membership stays vanilla (BP-37).");
            return;
        }

        if (!PatchRegistry.TryClaim(contains, Owner, PatchCategory.Cache))
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: WorldPawns.Contains is already owned by another local patch (BP-37).");
            return;
        }

        pawnsAliveField = AccessTools.FieldRefAccess<WorldPawns, List<Pawn>>("pawnsAlive");
        pawnsMothballedField = AccessTools.FieldRefAccess<WorldPawns, List<Pawn>>("pawnsMothballed");
        pawnsDeadField = AccessTools.FieldRefAccess<WorldPawns, HashSet<Pawn>>("pawnsDead");
        telemetrySlot = Telemetry.Register("fish.worldpawns.contains");
        harmony.Patch(contains,
            prefix: new HarmonyMethod(typeof(WorldPawnsContainsOptimization), nameof(ContainsPrefix)));
        installed = true;
        Diagnostics.SetAdvancedStatus(Def.Key,
            "Installed; stamp-validated membership snapshot over pawnsAlive/pawnsMothballed/pawnsDead.");
    }

    private static void Reset()
    {
        // Entries self-invalidate against the three stamps; only the
        // install latch resets so the next InstallAll re-patches after
        // UnpatchAll.
        installed = false;
    }

    public static bool ContainsPrefix(WorldPawns __instance, Pawn __0, ref bool __result)
    {
        // Null pawn: vanilla List/HashSet Contains semantics on null are
        // left to vanilla untouched.
        if (!installed || __instance == null || __0 == null || !UnityData.IsInMainThread)
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        var entry = caches.GetValue(__instance, static _ => new ContainsEntry());
        if (entry.Building)
        {
            // Reentrancy guard: a rebuild in progress (only reachable via
            // a custom Pawn equality member) never serves half-built data.
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        if (!CurrentStamps(__instance, out var aliveVersion, out var mothballedVersion, out var deadVersion))
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        if (entry.Valid
            && entry.AliveVersion == aliveVersion
            && entry.MothballedVersion == mothballedVersion
            && entry.DeadVersion == deadVersion)
        {
            Telemetry.Hit(telemetrySlot);
            __result = entry.Members.Contains(__0);
            return false;
        }

        entry.Building = true;
        try
        {
            entry.Members.Clear();
            var alive = pawnsAliveField(__instance);
            var mothballed = pawnsMothballedField(__instance);
            var dead = pawnsDeadField(__instance);
            if (alive == null || mothballed == null || dead == null)
            {
                entry.Valid = false;
                Telemetry.Miss(telemetrySlot);
                return true;
            }

            for (var i = 0; i < alive.Count; i++)
                entry.Members.Add(alive[i]);

            for (var i = 0; i < mothballed.Count; i++)
                entry.Members.Add(mothballed[i]);

            foreach (var pawn in dead)
                entry.Members.Add(pawn);

            // Only freeze the snapshot as valid if all three stamps are
            // unchanged since before the rebuild; a source mutation
            // during the build (only reachable via a reentrant equality
            // callback) leaves it invalid and this call falls back to
            // vanilla instead of serving a possibly mixed snapshot.
            if (CurrentStamps(__instance, out var a2, out var m2, out var d2)
                && a2 == aliveVersion && m2 == mothballedVersion && d2 == deadVersion)
            {
                entry.AliveVersion = aliveVersion;
                entry.MothballedVersion = mothballedVersion;
                entry.DeadVersion = deadVersion;
                entry.Valid = true;
            }
            else
            {
                entry.Valid = false;
                Telemetry.Miss(telemetrySlot);
                return true;
            }
        }
        finally
        {
            entry.Building = false;
        }

        Telemetry.Hit(telemetrySlot);
        __result = entry.Members.Contains(__0);
        return false;
    }

    private static bool CurrentStamps(
        WorldPawns instance, out int aliveVersion, out int mothballedVersion, out int deadVersion)
    {
        aliveVersion = 0;
        mothballedVersion = 0;
        deadVersion = 0;
        var alive = pawnsAliveField(instance);
        var mothballed = pawnsMothballedField(instance);
        var dead = pawnsDeadField(instance);
        if (alive == null || mothballed == null || dead == null)
            return false;

        aliveVersion = Stamps.Version(alive);
        mothballedVersion = Stamps.Version(mothballed);
        deadVersion = Stamps.HashSetVersion(dead);
        return true;
    }

    // Exact identity only: instance method declared on WorldPawns itself,
    // returning bool with a single Pawn parameter.
    private static MethodInfo StrictContains()
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Instance | BindingFlags.Static;
        foreach (var method in typeof(WorldPawns).GetMethods(flags))
        {
            if (method.Name != "Contains"
                || method.DeclaringType != typeof(WorldPawns)
                || method.IsStatic
                || method.ReturnType != typeof(bool))
            {
                continue;
            }

            var parameters = method.GetParameters();
            if (parameters.Length == 1 && parameters[0].ParameterType == typeof(Pawn))
                return method;
        }

        return null;
    }

    private static bool FieldIsExact(string name, Type fieldType)
    {
        var field = AccessTools.Field(typeof(WorldPawns), name);
        return field != null && field.FieldType == fieldType;
    }
}
