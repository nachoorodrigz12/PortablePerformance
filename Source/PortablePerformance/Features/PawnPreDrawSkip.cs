// Adapted from Free Performance (MIT, (c) 2026 Brage Evjen) for RimWorld 1.7.
// Portable Performance adaptation (BP-30, documentacion/04_plan/PLAN_MAESTRO.md L4).
//
// Evidencia verificada (1.7.5028, tmp\api-verified-game-dump-l4.txt +
// tmp\IlBodyScanTool, Assembly-CSharp.dll):
//   Verse.PawnRenderTree.Draw(PawnDrawParms) (121 instrucciones): por cada
//     PawnGraphicDrawRequest con material != null llama, en orden,
//     worker.PreDraw(node, material, parms)            (IL_00A2 callvirt)
//     block = worker.GetMaterialPropertyBlock(node, material, parms)
//                                                        (IL_00BB callvirt)
//     subworkers EditMaterialPropertyBlock(ref block), DrawMeshNowOrLater,
//     block.Clear(); fuera del if, worker.PostDraw(...).
//   PawnRenderNodeWorker.PreDraw(PawnRenderNode, Material, PawnDrawParms)
//     (base, 10 instrucciones): node.MatPropBlock.SetColor(Color,
//     parms.tint * material.color). get_MatPropBlock es un simple getter de
//     campo (3 instrucciones).
//   PawnRenderNodeWorker.GetMaterialPropertyBlock(...) (base, 56 instr.):
//     si GetGraphic == null devuelve null (el bloque no se usa en ese draw);
//     si no, toma node.MatPropBlock y escribe SIEMPRE el mismo canal Color
//     (statueColor si Statue, si no tint * material.color) antes de retornar.
//   => la escritura de la PreDraw base queda sobrescrita en el mismo draw,
//      antes de cualquier lectura del bloque (GetMaterialPropertyBlock y los
//      subworkers ven el valor post-GetMaterialPropertyBlock). Saltar la
//      PreDraw base no cambia ningun pixel ni estado observable.
//
// FP lo implementaba con un transpiler sobre Draw que sustituia la llamada a
// PreDraw por un helper con cache de overrides. Aqui no hace falta transpiler:
// un prefijo sobre la PreDraw base solo corre cuando el callvirt despacha al
// cuerpo base; los workers que la sobreescriben ni lo ven, y si un override
// llama a base.PreDraw(), el guard por DeclaringType (cacheado por tipo
// runtime) devuelve true y vanilla corre intacto. El guard ademas exige que
// el tipo runtime tampoco sobreescriba GetMaterialPropertyBlock: un override
// de GetMPB podria apoyarse en la escritura de la PreDraw base en vez de
// sobrescribir el canal Color, y ese worker queda vanilla. Guardas: hilo
// principal, y auto-off si Draw, PreDraw, GetMaterialPropertyBlock o el
// getter MatPropBlock tienen dueno ajeno (la secuencia PreDraw->GetMPB es la
// premisa de exactitud). El coste del guard es una comparacion de tipos
// cacheada frente a las 3 llamadas nativas del cuerpo base.

using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace PortablePerformance;

/// <summary>
/// BP-30 (plan L4): skips the base <c>PawnRenderNodeWorker.PreDraw</c> colour
/// write, which <c>GetMaterialPropertyBlock</c> unconditionally overwrites in
/// the same draw (see header IL evidence). Workers overriding PreDraw keep
/// their call; foreign patches on Draw/PreDraw/GetMaterialPropertyBlock/
/// MatPropBlock turn the feature off instead of guessing.
/// </summary>
internal sealed class PawnPreDrawSkipOptimization : IAdvancedOptimization
{
    public OptimizationDef GetDef() => Def;

    internal static readonly OptimizationDef Def = new OptimizationDef
    {
        Key = "predraw",
        Label = "Skip dead pawn PreDraw colour write  (exact)",
        Description = "Every pawn body part and apparel layer set a colour in PreDraw that " +
                      "GetMaterialPropertyBlock immediately overwrote in the same draw. This skips that " +
                      "dead write for workers that use the base PreDraw; workers overriding PreDraw keep " +
                      "theirs. Looks identical. Auto-off if another mod patches the draw sequence. Default ON.",
        DefaultOn = true,
        Install = Install,
        Reset = Reset,
    };

    private const string Owner = "PawnPreDrawSkip";

    private static readonly Dictionary<Type, bool> canSkipByType = new();
    private static int telemetrySlot = -1;
    private static bool installed;

    private static void Install(Harmony harmony)
    {
        if (installed)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Installed; dead base PreDraw colour write skipped (already installed).");
            return;
        }

        var preDraw = StrictMethod(
            typeof(PawnRenderNodeWorker), nameof(PawnRenderNodeWorker.PreDraw),
            typeof(void), typeof(PawnRenderNode), typeof(Material), typeof(PawnDrawParms));
        var getBlock = StrictMethod(
            typeof(PawnRenderNodeWorker), nameof(PawnRenderNodeWorker.GetMaterialPropertyBlock),
            typeof(MaterialPropertyBlock), typeof(PawnRenderNode), typeof(Material), typeof(PawnDrawParms));
        var draw = StrictMethod(
            typeof(PawnRenderTree), nameof(PawnRenderTree.Draw),
            typeof(void), typeof(PawnDrawParms));
        var matPropBlock = AccessTools.PropertyGetter(typeof(PawnRenderNode), nameof(PawnRenderNode.MatPropBlock));

        if (preDraw == null || getBlock == null || draw == null || matPropBlock == null)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: PawnRenderNodeWorker.PreDraw / GetMaterialPropertyBlock / PawnRenderTree.Draw / " +
                "MatPropBlock did not match the exact 1.7 shapes (SKIP-DOCUMENTADO, BP-30).");
            Log.Warning("[Portable Performance] pawn PreDraw sequence did not resolve to the exact 1.7 " +
                "shapes; pawn drawing stays vanilla (SKIP-DOCUMENTADO, BP-30).");
            return;
        }

        foreach (var method in new MethodBase[] { preDraw, getBlock, draw, matPropBlock })
        {
            if (Compat.HasForeignOwners(method, out var owners))
            {
                Diagnostics.SetAdvancedStatus(Def.Key,
                    "Off: " + method.DeclaringType?.Name + "." + method.Name +
                    " is patched by another mod (" + owners + "); the PreDraw->GetMaterialPropertyBlock " +
                    "sequence is not guaranteed, auto-off (BP-30).");
                return;
            }
        }

        if (!PatchRegistry.TryClaim(preDraw, Owner, PatchCategory.Filter))
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: PawnRenderNodeWorker.PreDraw is owned by another Portable Performance patch (BP-30).");
            return;
        }

        telemetrySlot = Telemetry.Register("predraw");
        harmony.Patch(preDraw,
            prefix: new HarmonyMethod(typeof(PawnPreDrawSkipOptimization), nameof(PreDrawPrefix)));
        installed = true;
        Diagnostics.SetAdvancedStatus(Def.Key,
            "Installed; base PreDraw skipped only where PreDraw is not overridden (exact per Draw/GetMPB IL).");
    }

    private static void Reset()
    {
        installed = false;
        canSkipByType.Clear();
    }

    public static bool PreDrawPrefix(
        PawnRenderNodeWorker __instance, PawnRenderNode node, Material mat, PawnDrawParms parms)
    {
        if (!installed || !UnityData.IsInMainThread || !CanSkipBasePreDraw(__instance.GetType()))
        {
            Telemetry.Miss(telemetrySlot);
            return true;
        }

        Telemetry.Hit(telemetrySlot);
        return false;
    }

    // True only when the runtime worker type uses the base PreDraw AND the
    // base GetMaterialPropertyBlock (whose unconditional same-draw colour
    // overwrite is the exactness premise). Workers overriding either keep
    // their vanilla calls. Cached per type; worker types are a small closed
    // set created by the render tree.
    private static bool CanSkipBasePreDraw(Type type)
    {
        if (!canSkipByType.TryGetValue(type, out var result))
        {
            var preDraw = type.GetMethod(
                nameof(PawnRenderNodeWorker.PreDraw),
                BindingFlags.Public | BindingFlags.Instance);
            var getBlock = type.GetMethod(
                nameof(PawnRenderNodeWorker.GetMaterialPropertyBlock),
                BindingFlags.Public | BindingFlags.Instance);
            result = preDraw != null && preDraw.DeclaringType == typeof(PawnRenderNodeWorker)
                && getBlock != null && getBlock.DeclaringType == typeof(PawnRenderNodeWorker);
            canSkipByType[type] = result;
        }

        return result;
    }

    // Exact identity only: instance method declared on the given type with
    // the exact return and parameter types.
    private static MethodInfo StrictMethod(
        Type declaringType, string name, Type returnType, params Type[] parameterTypes)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Instance | BindingFlags.Static;
        foreach (var method in declaringType.GetMethods(flags))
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
