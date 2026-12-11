// Copyright (c) 2023 bradson
// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
//
// Portable Performance adaptation for RimWorld 1.7 (BP-12/BP-13,
// documentacion/04_plan/PLAN_MAESTRO.md §1.3 A*03/A*04). Concept and target selection
// come from Performance-Fish MiscOptimizations/MiscPrepatchedOptimizations;
// the reimplementations below are written from the vanilla 1.7 IL (no
// Performance-Fish source line is copied), and the verification gates,
// generic-routing probe and skip diagnostics are original code.
//
// Cuerpos verificados con desensamblado completo de IL (tmp\IlBodyScanTool,
// Assembly-CSharp.dll 1.7.5028) y firmas con tmp\api-verified-game-dump-l3a.txt:
//   GenGrid.InBounds(IntVec3, Map): static bool; 21 instrucciones:
//     var size = map.info.Size;
//     if ((ulong)(uint)c.x >= (ulong)size.x) return false;   // conv.u8/conv.i8/bge
//     return (ulong)(uint)c.z < (ulong)size.z;               // conv.u8/conv.i8/clt
//   GenList.ListFullCopy<T>(List<T> source): static List<T>; 22 instrucciones:
//     new List<T>(source.Count) + bucle Add elemento a elemento.
//   GenCollection.FirstOrDefault<T>(List<T> list, Predicate<T> predicate):
//     static T; 28 instrucciones: GetEnumerator + try/finally + predicate.Invoke.
// Las dos features son "micro-reemplazos" cuyo guard (despacho del prefijo
// Harmony) puede costar más que la ruta vanilla. Activas por defecto desde
// L13 por decisión del usuario (§2.1-5 queda como riesgo documentado: el
// despacho puede superar el ahorro). No registran nada en
// FishCacheGc: ninguna mantiene estado con clave Thing (BP-12/13 son funciones
// puras).

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using PurePatcher.Annotations;
using Verse;

namespace PortablePerformance;

/// <summary>
/// A*03 (plan §1.3, BP-12): exact reimplementation of the verified 1.7 body of
/// <c>GenGrid.InBounds(IntVec3, Map)</c>, served from a prefix that skips the original.
/// The comparison widths and branch structure are preserved exactly (zero-extended cell
/// coordinates against sign-extended map sizes, as in the vanilla IL).
///
/// Default ON since L13 by user decision. Residual risk (§2.1-5): Fish won here by swapping
/// the method body with Cecil (zero dispatch), which this engine forbids; a Harmony
/// prefix instead pays wrapper dispatch on every call and removes the JIT inlining of
/// InBounds at every call site (ThingGrid.RegisterInCell / DeregisterInCell call it per
/// registered cell). That guard may cost more than the 21-instruction body; the body
/// itself is an exact reimplementation, so only the dispatch cost is at risk.
/// </summary>
// M1 (migracion PurePatcher, D2/D8): la clase es publica y el core es
// publico porque el cuerpo [ReplaceMethod] se transplanta a Assembly-CSharp
// y desde ahi llama a InBoundsCoreM1 en este assembly; Harmony y PurePatcher
// son wrappers finos del mismo core (misma semantica, incl. NRE con map null
// en map.Size, el mismo punto que vanilla).
public sealed class GenGridInBoundsOptimization : IAdvancedOptimization
{
    // Implementacion explicita: la clase es publica para el cuerpo
    // transplantado, pero la interfaz y OptimizationDef siguen internos.
    OptimizationDef IAdvancedOptimization.GetDef() => Def;

    internal static readonly OptimizationDef Def = new OptimizationDef
    {
        Key = "inbounds",
        Label = "GenGrid.InBounds reimplementation  (exact)",
        Description = "Replaces the body of GenGrid.InBounds(IntVec3, Map) with a straight reimplementation of " +
                      "the verified 1.7 IL: same comparisons, same branches, same results. Default ON (L13). " +
                      "Riesgo residual (§2.1-5): el prefijo Harmony paga el despacho del wrapper en cada " +
                      "llamada y anula el inlining del cuerpo en los call-sites; Fish ganaba con reemplazo " +
                      "de cuerpo vía Cecil, prohibido aquí, así que el despacho puede costar más que el " +
                      "cuerpo vanilla de 21 instrucciones. El cuerpo en sí es exacto. " +
                      "PurePatcher (opcional, fork Vortex.PurePatcher): si el fork esta activo, el mismo " +
                      "core se hornea como cuerpo en Assembly-CSharp tras el ciclo de reinicio gestionado " +
                      "del fork la primera vez con huella nueva; el toggle en vivo no deshornea el cuerpo, " +
                      "pero este core es computo exacto identico a vanilla (sin cache), asi que apagar la " +
                      "feature no cambia resultados. Sin PurePatcher corre por Harmony como siempre.",
        DefaultOn = true,
        Install = Install,
    };

    private const string Owner = "GenGridInBounds";

    private static void Install(Harmony harmony)
    {
        var gate = PurePatcherGate.InboundsGate;
        var inBounds = AccessTools.Method(
            typeof(GenGrid),
            nameof(GenGrid.InBounds),
            new[] { typeof(IntVec3), typeof(Map) });
        if (!IsExact(inBounds, typeof(GenGrid), typeof(bool), typeof(IntVec3), typeof(Map)))
        {
            gate.Enabled = false;
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: GenGrid.InBounds(IntVec3, Map) did not match the exact expected 1.7 signature.");
            return;
        }

        // Clasificacion L15 (Compat): postfix-only ajeno tolerado; prefijo/
        // transpiler/finalizer ajeno bloqueante. Con cuerpo PurePatcher
        // aplicado, lo bloqueante pone el gate en compute-only (el core es
        // vanilla-equivalente: resultado correcto, beneficio cedido).
        var foreignBlocked = Compat.HasForeignOwners(inBounds, out var reason);
        gate.ForeignBlocked = foreignBlocked;
        gate.ForeignReason = reason;
        // Llave maestra PurePatcher OFF = como si no estuviera aplicado:
        // la ruta Harmony instala normal (HarmonyOwnsCache=true abajo).
        var ppApplied = PurePatcherGate.BodyApplied && PurePatcherGate.MasterEnabled;

        if (foreignBlocked && !ppApplied)
        {
            // Conducta historica sin PurePatcher: auto-off antes del claim.
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: GenGrid.InBounds(IntVec3, Map) is patched by another mod: " + reason);
            return;
        }

        if (!PatchRegistry.TryClaim(inBounds, Owner, PatchCategory.Filter))
        {
            gate.Enabled = false;
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: GenGrid.InBounds(IntVec3, Map) is already owned by another local patch.");
            return;
        }

        if (!ProbeCore(out var probeDetail))
        {
            gate.Enabled = false;
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: inbounds core probe failed (" + probeDetail + "); vanilla runs untouched.");
            Log.Warning("[Portable Performance] inbounds core probe failed: " + probeDetail);
            return;
        }

        if (ppApplied)
        {
            // pathState PurePatcher: el cuerpo horneado ya sirve; Harmony NO
            // instala el prefijo (nunca doble servicio). La correccion no
            // depende de la deteccion: si HarmonyOwnsCache quedara en false
            // por un falso positivo, el cuerpo computa el core exacto.
            gate.HarmonyOwnsCache = false;
            var detail = foreignBlocked
                ? "PurePatcher body active; foreign blocking owner (" + reason +
                  ") ceded: body computes the exact vanilla-equivalent core. "
                : "PurePatcher body active; Harmony prefix not installed (pathState PurePatcher). ";
            Diagnostics.SetAdvancedStatus(Def.Key,
                detail + "Core probe OK (" + probeDetail + "). " + PurePatcherGate.AppliedDiagnostic +
                "; " + gate.DescribeState() + ".");
            Log.Message("[Portable Performance] inbounds: " + detail.Trim() +
                        " Probe " + probeDetail + ". " + PurePatcherGate.AppliedDiagnostic);
            return;
        }

        gate.HarmonyOwnsCache = true;
        harmony.Patch(inBounds,
            prefix: new HarmonyMethod(typeof(GenGridInBoundsOptimization), nameof(InBoundsPrefix)));
        Diagnostics.SetAdvancedStatus(Def.Key,
            "Installed (Harmony); exact body reimplementation. Default ON (L13); residual risk: the prefix dispatch " +
            "may cost more than the 21-instruction vanilla body (§2.1-5). Core probe OK (" + probeDetail + "). " +
            PurePatcherGate.AppliedDiagnostic + "; " + gate.DescribeState() + ".");
    }

    /// <summary>
    /// Sonda de casos borde sobre el core real (patron ProbeRouting): contra
    /// el tamano (10,10) y el wrapper con map null (debe lanzar
    /// NullReferenceException en map.Size, como vanilla). Crea detalle legible.
    /// </summary>
    private static bool ProbeCore(out string detail)
    {
        var size = new IntVec3(10, 0, 10);
        var cases = new (IntVec3 Cell, bool Expected, string Name)[]
        {
            (new IntVec3(0, 0, 0), true, "(0,0)=true"),
            (new IntVec3(-1, 0, 0), false, "(-1,0)=false"),
            (new IntVec3(size.x, 0, 0), false, "(size.x,0)=false"),
            (new IntVec3(0, 0, size.z), false, "(0,size.z)=false"),
        };
        foreach (var (cell, expected, name) in cases)
        {
            var got = InBoundsCore(cell, size);
            if (got != expected)
            {
                detail = "case " + name + " got " + got;
                return false;
            }
        }

        try
        {
            _ = InBoundsPurePatcherBody(new IntVec3(0, 0, 0), null);
            detail = "map-null did not throw";
            return false;
        }
        catch (NullReferenceException)
        {
            // Esperado: mismo punto que vanilla (map.Size con map null).
        }
        catch (Exception ex)
        {
            detail = "map-null threw " + ex.GetType().Name + " (expected NullReferenceException)";
            return false;
        }

        detail = "(0,0)=true, (-1,0)=false, (size.x,0)=false, (0,size.z)=false, map-null=NRE: all OK";
        return true;
    }

    // Verified 1.7.5028 body (tmp\IlBodyScanTool, 21 instructions / 47 bytes).
    // (long)(uint)c.x compiles to conv.u4 + conv.u8 (zero extension), size.x is
    // promoted with conv.i8 (sign extension), and >= is the same signed compare
    // as the vanilla bge. Map.Size is the public getter of the same MapInfo.Size
    // field that vanilla reads through map.info (verified IL of both getters).
    // Null map throws NullReferenceException at the same point vanilla does.
    // Core unico compartido (D8): prefijo Harmony y cuerpo PurePatcher lo
    // llaman; la sobrecarga por tamano existe solo para la sonda de Install.
    public static bool InBoundsCore(IntVec3 c, IntVec3 size)
    {
        if ((long)(uint)c.x >= size.x)
            return false;

        return (long)(uint)c.z < size.z;
    }

    public static bool InBoundsCore(IntVec3 c, Map map)
    {
        var size = map.Size;
        return InBoundsCore(c, size);
    }

    /// <summary>
    /// Cuerpo PurePatcher de <c>GenGrid.InBounds(IntVec3, Map)</c> (firma
    /// estatica exacta exigida por IsExact y por el fork). Sin cache ni
    /// telemetria por llamada (ruta caliente): el core ES el computo vanilla,
    /// asi que gate ON/OFF/blocked dan el mismo resultado exacto.
    /// </summary>
    [ReplaceMethod(typeof(GenGrid), nameof(GenGrid.InBounds))]
    public static bool InBoundsPurePatcherBody(IntVec3 c, Map map)
        => InBoundsCore(c, map);

    private static bool InBoundsPrefix(IntVec3 c, Map map, ref bool __result)
    {
        __result = InBoundsCore(c, map);
        return false;
    }

    private static bool IsExact(
        MethodBase method, Type declaringType, Type returnType, params Type[] parameterTypes)
    {
        if (method is not MethodInfo info
            || info.DeclaringType != declaringType
            || !info.IsStatic
            || info.ReturnType != returnType)
        {
            return false;
        }

        var parameters = info.GetParameters();
        if (parameters.Length != parameterTypes.Length)
            return false;

        for (var i = 0; i < parameters.Length; i++)
            if (parameters[i].ParameterType != parameterTypes[i])
                return false;

        return true;
    }
}

/// <summary>
/// A*04 (plan §1.3, BP-13): exact reimplementations of the two generic list helpers,
/// <c>GenList.ListFullCopy&lt;T&gt;</c> and <c>GenCollection.FirstOrDefault&lt;T&gt;</c>.
/// ListFullCopy allocates through the <c>List&lt;T&gt;(IEnumerable&lt;T&gt;)</c> constructor,
/// which copies the whole range in one bulk CopyTo, instead of Add-ing element by element;
/// FirstOrDefault walks the list with the indexer instead of GetEnumerator/try/finally.
///
/// Patching a generic method definition does not always route closed instantiations
/// through the patch on .NET runtimes, so Install probes the patched definitions with a
/// reference-type instantiation (List&lt;object&gt;) and a value-type instantiation
/// (List&lt;int&gt;) before accepting the feature; if any probe fails to route or to
/// return the right element, both patches are removed and the skip is documented.
///
/// Off by default since the recommended-config pass (advanced group), with
/// the routing probe kept: if Harmony 3 does
/// not route the closed instantiations, Install removes both patches and records the
/// reason (the feature stays registered, nothing breaks). Residual risks (§2.1-5): the
/// prefix dispatch may cost more than what the loops save, and a predicate that mutates
/// its list mid-scan no longer throws the enumerator's version exception
/// (FirstOrDefault's only divergence from vanilla).
/// </summary>
internal sealed class GenCollectionMicroOptimization : IAdvancedOptimization
{
    public OptimizationDef GetDef() => Def;

    internal static readonly OptimizationDef Def = new OptimizationDef
    {
        Key = "genmicro",
        Label = "GenList.ListFullCopy + GenCollection.FirstOrDefault  (exact)",
        Description = "Replaces two generic list helpers with straight loops: ListFullCopy copies with the bulk " +
                      "List<T> constructor instead of element-by-element Add, and FirstOrDefault walks the list " +
                      "with the indexer instead of GetEnumerator and try/finally. Exact for normal use; a " +
                      "predicate that mutates its list mid-scan no longer throws the enumerator's version " +
                      "exception (única divergencia). Apagada por defecto (avanzada; el ruteo genérico no " +
                      "está ejercitado en runtime) con sonda de ruteo: Harmony 3 no siempre enruta las " +
                      "instancias cerradas de un parche sobre la definición genérica; Install lo sondea con " +
                      "List<object> y List<int> y, si el sondeo falla, desinstala ambos parches y registra " +
                      "el motivo (la feature queda registrada, vanilla intacta). Riesgo residual (§2.1-5): " +
                      "el despacho del prefijo puede costar más que lo ahorrado.",
        DefaultOn = false,
        Install = Install,
    };

    private const string Owner = "GenCollectionMicro";
    private const string HarmonyId = "PortablePerformance.Main";

    // Probe-only counters: the hot paths read probeActive once and count nothing
    // outside the Install-time probe.
    private static bool probeActive;
    private static int probeHits;

    private static void Install(Harmony harmony)
    {
        var listFullCopy = AccessTools.Method(typeof(GenList), nameof(GenList.ListFullCopy));
        var firstOrDefault = AccessTools.Method(typeof(GenCollection), nameof(GenCollection.FirstOrDefault));
        if (!IsExactListHelper(listFullCopy, typeof(GenList), needsPredicate: false)
            || !IsExactListHelper(firstOrDefault, typeof(GenCollection), needsPredicate: true))
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: GenList.ListFullCopy<T>(List<T>) or GenCollection.FirstOrDefault<T>(List<T>, Predicate<T>) " +
                "did not match the exact expected 1.7 generic definition.");
            return;
        }

        if (Compat.HasForeignOwners(listFullCopy, out var reason)
            || Compat.HasForeignOwners(firstOrDefault, out reason))
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: a generic list helper is patched by another mod: " + reason);
            return;
        }

        if (!PatchRegistry.TryClaim(listFullCopy, Owner, PatchCategory.Filter)
            || !PatchRegistry.TryClaim(firstOrDefault, Owner, PatchCategory.Filter))
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: a generic list helper is already owned by another local patch.");
            return;
        }

        try
        {
            harmony.Patch(listFullCopy,
                prefix: new HarmonyMethod(typeof(GenCollectionMicroOptimization), nameof(ListFullCopyPrefix)));
        }
        catch (Exception ex)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: Harmony 3 refused to patch the GenList.ListFullCopy<T> definition: " + ex.Message);
            Log.Warning("[Portable Performance] GenList.ListFullCopy<T> was not patched: " + ex.Message);
            return;
        }

        try
        {
            harmony.Patch(firstOrDefault,
                prefix: new HarmonyMethod(typeof(GenCollectionMicroOptimization), nameof(FirstOrDefaultPrefix)));
        }
        catch (Exception ex)
        {
            harmony.Unpatch(listFullCopy, HarmonyPatchType.Prefix, HarmonyId);
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: Harmony 3 refused to patch the GenCollection.FirstOrDefault<T> definition: " + ex.Message);
            Log.Warning("[Portable Performance] GenCollection.FirstOrDefault<T> was not patched: " + ex.Message);
            return;
        }

        if (!ProbeRouting(harmony, listFullCopy, firstOrDefault))
            return;

        Diagnostics.SetAdvancedStatus(Def.Key,
            "Installed; exact bulk-copy and first-match loops, generic routing probed with List<object> and " +
            "List<int>. Default ON (L13); if routing had failed, both patches would have been removed.");
    }

    // Verified 1.7.5028 body (tmp\IlBodyScanTool, 22 instructions): vanilla allocates
    // with new List<T>(source.Count) and Add()s element by element; the
    // List<T>(IEnumerable<T>) constructor takes the ICollection<T> fast path and
    // copies the whole range in one CopyTo. Same contents, same order, same
    // NullReferenceException on a null source.
    private static bool ListFullCopyPrefix<T>(List<T> source, ref List<T> __result)
    {
        if (Volatile.Read(ref probeActive))
            Interlocked.Increment(ref probeHits);
        __result = new List<T>(source);
        return false;
    }

    // Verified 1.7.5028 body (tmp\IlBodyScanTool, 28 instructions): vanilla walks the
    // list with List<T>.Enumerator inside try/finally and invokes the predicate per
    // element; the indexer loop has no enumerator, no try/finally and one bounds
    // check per element. Known divergence: a predicate that mutates its list
    // mid-scan no longer throws the enumerator's version exception.
    private static bool FirstOrDefaultPrefix<T>(List<T> list, Predicate<T> predicate, ref T __result)
    {
        if (Volatile.Read(ref probeActive))
            Interlocked.Increment(ref probeHits);
        var count = list.Count;
        for (var i = 0; i < count; i++)
        {
            var element = list[i];
            if (predicate(element))
            {
                __result = element;
                return false;
            }
        }

        __result = default;
        return false;
    }

    /// <summary>
    /// Proves the patched generic definitions actually route closed instantiations:
    /// one reference-type instantiation (shared canonical code on .NET) and one
    /// value-type instantiation (separately compiled code). Any failure removes both
    /// patches and records the documented skip; vanilla then runs untouched.
    /// </summary>
    private static bool ProbeRouting(Harmony harmony, MethodBase listFullCopy, MethodBase firstOrDefault)
    {
        bool routed;
        try
        {
            probeActive = true;
            routed = ProbeListFullCopyObject((MethodInfo)listFullCopy)
                && ProbeFirstOrDefaultObject((MethodInfo)firstOrDefault)
                && ProbeListFullCopyInt((MethodInfo)listFullCopy)
                && ProbeFirstOrDefaultInt((MethodInfo)firstOrDefault);
        }
        catch (Exception ex)
        {
            Log.Warning("[Portable Performance] genmicro routing probe threw: " + ex.Message);
            routed = false;
        }
        finally
        {
            probeActive = false;
        }

        if (routed)
            return true;

        harmony.Unpatch(listFullCopy, HarmonyPatchType.Prefix, HarmonyId);
        harmony.Unpatch(firstOrDefault, HarmonyPatchType.Prefix, HarmonyId);
        Diagnostics.SetAdvancedStatus(Def.Key,
            "Off: Harmony 3 on this runtime did not route the closed generic instantiations through the " +
            "definition patch (probed with List<object> and List<int>); both patches were removed and " +
            "vanilla runs untouched.");
        Log.Warning("[Portable Performance] GenList.ListFullCopy/GenCollection.FirstOrDefault: the generic " +
            "definition patch did not route closed instantiations; unpatched (SKIP-DOCUMENTADO, BP-13).");
        return false;
    }

    private static bool ProbeListFullCopyObject(MethodInfo definition)
    {
        var closed = definition.MakeGenericMethod(typeof(object));
        var call = (Func<List<object>, List<object>>)Delegate.CreateDelegate(
            typeof(Func<List<object>, List<object>>), closed);
        var marker = new object();
        var before = Volatile.Read(ref probeHits);
        var copy = call(new List<object> { marker });
        return Volatile.Read(ref probeHits) > before
            && copy != null && copy.Count == 1 && ReferenceEquals(copy[0], marker);
    }

    private static bool ProbeFirstOrDefaultObject(MethodInfo definition)
    {
        var closed = definition.MakeGenericMethod(typeof(object));
        var call = (Func<List<object>, Predicate<object>, object>)Delegate.CreateDelegate(
            typeof(Func<List<object>, Predicate<object>, object>), closed);
        var marker = new object();
        var before = Volatile.Read(ref probeHits);
        var result = call(new List<object> { new object(), marker }, element => ReferenceEquals(element, marker));
        return Volatile.Read(ref probeHits) > before && ReferenceEquals(result, marker);
    }

    private static bool ProbeListFullCopyInt(MethodInfo definition)
    {
        var closed = definition.MakeGenericMethod(typeof(int));
        var call = (Func<List<int>, List<int>>)Delegate.CreateDelegate(
            typeof(Func<List<int>, List<int>>), closed);
        var before = Volatile.Read(ref probeHits);
        var copy = call(new List<int> { 41, 1 });
        return Volatile.Read(ref probeHits) > before
            && copy != null && copy.Count == 2 && copy[0] == 41 && copy[1] == 1;
    }

    private static bool ProbeFirstOrDefaultInt(MethodInfo definition)
    {
        var closed = definition.MakeGenericMethod(typeof(int));
        var call = (Func<List<int>, Predicate<int>, int>)Delegate.CreateDelegate(
            typeof(Func<List<int>, Predicate<int>, int>), closed);
        var before = Volatile.Read(ref probeHits);
        var result = call(new List<int> { 5, 7, 9 }, static value => value == 7);
        return Volatile.Read(ref probeHits) > before && result == 7;
    }

    private static bool IsExactListHelper(
        MethodBase method, Type declaringType, bool needsPredicate)
    {
        if (method is not MethodInfo info
            || info.DeclaringType != declaringType
            || !info.IsStatic
            || !info.IsGenericMethodDefinition
            || info.GetGenericArguments().Length != 1)
        {
            return false;
        }

        var argument = info.GetGenericArguments()[0];
        var expectedParameters = needsPredicate
            ? new[] { typeof(List<>).MakeGenericType(argument), typeof(Predicate<>).MakeGenericType(argument) }
            : new[] { typeof(List<>).MakeGenericType(argument) };
        var expectedReturn = needsPredicate ? argument : typeof(List<>).MakeGenericType(argument);

        if (info.ReturnType != expectedReturn)
            return false;

        var parameters = info.GetParameters();
        if (parameters.Length != expectedParameters.Length)
            return false;

        for (var i = 0; i < parameters.Length; i++)
            if (parameters[i].ParameterType != expectedParameters[i])
                return false;

        return true;
    }
}

