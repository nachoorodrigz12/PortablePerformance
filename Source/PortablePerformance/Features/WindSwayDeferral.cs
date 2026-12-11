// Adapted from Free Performance (MIT, (c) 2026 Brage Evjen) and the
// PerformanceOptimizer 1.6 WindManager pattern (MIT) for RimWorld 1.7.
// Portable Performance adaptation (BP-29, documentacion/04_plan/PLAN_MAESTRO.md L4).
//
// Evidencia verificada (1.7.5028, tmp\api-verified-game-dump-l4.txt +
// tmp\IlBodyScanTool, Assembly-CSharp.dll): WindManager.WindManagerTick()
// (149 instrucciones) hace TRES cosas:
//   1. IL_0000-0132: calcula cachedWindSpeed (ruido BaseWindSpeedAt, factor y
//      offset del clima, condiciones de juego MinWindSpeed, maximo con los
//      CompWindSource de la lista ThingsInGroup(47)). cachedWindSpeed es
//      visible para la simulacion (WindSpeed lo devuelve; turbinas y plantas
//      lo leen), asi que un early-ret de metodo completo cuando
//      !Prefs.PlantWindSway congelaria el viento: NO es exacto.
//   2. IL_0134-0160: si Prefs.PlantWindSway, plantSwayHead += min(WindSpeed,1);
//      si no, plantSwayHead = 0f (el unico stfld precedido de ldc.r4 0).
//   3. IL_0165-01A5: si Find.CurrentMap == map, bucle Material.SetFloat(
//      ShaderPropertyIDs.SwayHead, plantSwayHead) sobre plantMaterials.
// vanilla tambien ejecuta el bucle con sway desactivado (escribe 0 en cada
// tick), y WindManager.Notify_PlantMaterialCreated solo hace Add a la lista
// (4 instrucciones, sin SetFloat).
//
// Implementacion (la de PO, no la de FP): transpiler con patron exacto (un
// solo sitio stfld plantSwayHead tras ldc.r4 0 y un solo sitio tras add en
// la rama on; si algun conteo no es 1, el metodo queda vanilla y la feature
// se desinstala) que inserta, tras el store a 0, `if (SkipSwayLoop(this))
// return;` antes del bucle, y tras el store de la rama on una llamada de
// reset (sin rama: olvida el estado "zeroed" para que un off posterior
// vuelva a escribir el 0 una vez, como haria vanilla). El helper replica en
// una sola pasada la escritura a 0 que vanilla haria en el tick de
// transicion on->off (y al aparecer un material nuevo), y solo entonces
// salta el bucle en los ticks siguientes con sway desactivado: mismas
// llamadas nativas, mismo estado observable, sin el SetFloat 1x/frame
// diferido de FP (descartado por el plan: es el aproximado de BP-46).

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace PortablePerformance;

/// <summary>
/// BP-29 (plan L4): when plant wind sway is disabled in prefs, skip the
/// per-tick <c>Material.SetFloat</c> loop over every plant material (after a
/// single transition flush that writes the same 0 vanilla would write).
/// The wind-speed computation that precedes the sway block always runs, so
/// simulation state is identical. Loop-level early-ret via an exact-pattern
/// transpiler; see the file header for the verified 1.7 IL evidence.
/// </summary>
internal sealed class WindSwayDeferralOptimization : IAdvancedOptimization
{
    public OptimizationDef GetDef() => Def;

    internal static readonly OptimizationDef Def = new OptimizationDef
    {
        Key = "windsway",
        Label = "Skip plant-sway shader writes while sway is disabled  (exact)",
        Description = "With plant wind sway disabled in options, vanilla still loops over every plant " +
                      "material each tick writing sway head 0. This returns before that loop (the wind-speed " +
                      "computation before it still runs every tick, so simulation is unchanged), after one " +
                      "transition pass that writes the same 0 vanilla would write. The once-per-frame " +
                      "SetFloat deferral is NOT implemented (approximate, stays out). Default ON.",
        DefaultOn = true,
        Install = Install,
        Reset = Reset,
    };

    private const string Owner = "WindSwayDeferral";
    private const string HarmonyId = "PortablePerformance.Main";

    private static int telemetrySlot = -1;
    private static bool installed;
    private static int swayHeadId;

    // WindManager.map and WindManager.plantMaterials are private in 1.7
    // (verified by compiling against Assembly-CSharp.dll; the metadata dump
    // labels every field public). Resolved once at Install.
    private static FieldInfo mapField;
    private static FieldInfo plantMaterialsField;
    private static bool transpilerMatched;
    private static bool materialsZeroed;
    private static int zeroedCount = -1;

    private static void Install(Harmony harmony)
    {
        if (installed)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Installed; sway shader loop skipped while sway is disabled (already installed).");
            return;
        }

        var tick = StrictMethod();
        if (tick == null)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: WindManager.WindManagerTick() did not match the exact 1.7 signature " +
                "(SKIP-DOCUMENTADO, BP-29).");
            Log.Warning("[Portable Performance] WindManager.WindManagerTick did not resolve to the exact " +
                "1.7 signature; wind sway stays vanilla (SKIP-DOCUMENTADO, BP-29).");
            return;
        }

        var swayHeadField = AccessTools.Field(typeof(ShaderPropertyIDs), "SwayHead");
        if (swayHeadField == null || swayHeadField.GetValue(null) is not int)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: ShaderPropertyIDs.SwayHead did not resolve; wind sway stays vanilla (BP-29).");
            return;
        }
        swayHeadId = (int)swayHeadField.GetValue(null);

        mapField = AccessTools.Field(typeof(WindManager), "map");
        plantMaterialsField = AccessTools.Field(typeof(WindManager), "plantMaterials");
        if (mapField == null || plantMaterialsField == null)
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: WindManager.map / plantMaterials fields did not resolve; wind sway stays vanilla (BP-29).");
            return;
        }

        if (Compat.HasForeignOwners(tick, out var owners))
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: WindManager.WindManagerTick is patched by another mod (" + owners +
                "); auto-off, vanilla runs untouched (BP-29).");
            return;
        }

        if (!PatchRegistry.TryClaim(tick, Owner, PatchCategory.Gate))
        {
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: WindManager.WindManagerTick is owned by another Portable Performance patch (BP-29).");
            return;
        }

        telemetrySlot = Telemetry.Register("windsway");
        Volatile.Write(ref transpilerMatched, false);
        harmony.Patch(tick,
            transpiler: new HarmonyMethod(typeof(WindSwayDeferralOptimization), nameof(Transpiler)));

        if (!Volatile.Read(ref transpilerMatched))
        {
            harmony.Unpatch(tick, HarmonyPatchType.Transpiler, HarmonyId);
            Diagnostics.SetAdvancedStatus(Def.Key,
                "Off: WindManagerTick IL did not contain the exact plantSwayHead = 0f site; transpiler " +
                "removed, vanilla runs untouched (SKIP-DOCUMENTADO, BP-29).");
            Log.Warning("[Portable Performance] WindManagerTick did not match the exact sway-head store; " +
                "wind sway stays vanilla (SKIP-DOCUMENTADO, BP-29).");
            return;
        }

        installed = true;
        Diagnostics.SetAdvancedStatus(Def.Key,
            "Installed; sway SetFloat loop returned early while PlantWindSway is off (wind speed still ticks).");
    }

    private static void Reset()
    {
        installed = false;
        materialsZeroed = false;
        zeroedCount = -1;
        Volatile.Write(ref transpilerMatched, false);
    }

    /// <summary>
    /// Exact-pattern transpiler (Received: instructions + ILGenerator).
    /// Finds the single `ldc.r4 0; stfld WindManager.plantSwayHead` store (the
    /// sway-off branch) and inserts `if (SkipSwayLoop(this)) return;` right
    /// after it, plus the single sway-on store (preceded by `add`) gets a
    /// result-discarding SkipSwayLoop call that only resets the zeroed state.
    /// Any other site count leaves the method untouched.
    /// </summary>
    public static IEnumerable<CodeInstruction> Transpiler(
        IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        var list = new List<CodeInstruction>(instructions);
        var plantSwayHead = AccessTools.Field(typeof(WindManager), "plantSwayHead");
        if (plantSwayHead == null)
        {
            Log.Message("[Portable Performance] WindSwayDeferral: plantSwayHead field did not resolve; left as is.");
            return list;
        }

        var offSite = -1;
        var offSites = 0;
        var onSite = -1;
        var onSites = 0;
        for (var i = 1; i < list.Count; i++)
        {
            if (list[i].opcode != OpCodes.Stfld || !list[i].OperandIs(plantSwayHead))
                continue;

            if (list[i - 1].opcode == OpCodes.Ldc_R4
                && list[i - 1].operand is float value && value == 0f
                && i + 1 < list.Count)
            {
                offSite = i;
                offSites++;
            }
            else if (list[i - 1].opcode == OpCodes.Add)
            {
                onSite = i;
                onSites++;
            }
        }

        if (offSites != 1 || onSites != 1)
        {
            Log.Message("[Portable Performance] WindSwayDeferral: found " + offSites +
                " plantSwayHead = 0f stores and " + onSites +
                " sway-on stores instead of 1 each; left as is.");
            return list;
        }

        var helper = AccessTools.Method(typeof(WindSwayDeferralOptimization), nameof(SkipSwayLoop));
        var continueLabel = generator.DefineLabel();
        list[offSite + 1].labels.Add(continueLabel);
        // Insert at the later index first so onSite stays valid.
        list.InsertRange(offSite + 1, new[]
        {
            new CodeInstruction(OpCodes.Ldarg_0),
            new CodeInstruction(OpCodes.Call, helper),
            new CodeInstruction(OpCodes.Brfalse_S, continueLabel),
            new CodeInstruction(OpCodes.Ret),
        });
        list.InsertRange(onSite + 1, new[]
        {
            new CodeInstruction(OpCodes.Ldarg_0),
            new CodeInstruction(OpCodes.Call, helper),
            new CodeInstruction(OpCodes.Pop),
        });
        Volatile.Write(ref transpilerMatched, true);
        return list;
    }

    /// <summary>
    /// True = the SetFloat loop was handled (or provably would not run), so
    /// WindManagerTick returns here. Called only from the sway-off branch,
    /// after plantSwayHead was already stored as 0 by vanilla.
    /// </summary>
    public static bool SkipSwayLoop(WindManager self)
    {
        if (!installed || self == null)
            return false;

        if (Prefs.PlantWindSway)
        {
            // Sway back on: vanilla loop resumes below; forget the zeroed state.
            materialsZeroed = false;
            zeroedCount = -1;
            return false;
        }

        if (!UnityData.IsInMainThread)
            return false;

        if (Find.CurrentMap != mapField.GetValue(self) as Map)
        {
            // Vanilla would branch straight to ret without touching materials.
            Telemetry.Hit(telemetrySlot);
            return true;
        }

        var materials = plantMaterialsField.GetValue(null) as List<Material>;
        if (materials == null)
            return false;

        if (materialsZeroed && materials.Count == zeroedCount)
        {
            Telemetry.Hit(telemetrySlot);
            return true;
        }

        // Transition (or a new plant material appeared): write the same 0
        // vanilla would write this tick, exactly once.
        for (var i = 0; i < materials.Count; i++)
        {
            var material = materials[i];
            if (material != null)
                material.SetFloat(swayHeadId, 0f);
        }

        materialsZeroed = true;
        zeroedCount = materials.Count;
        Telemetry.Hit(telemetrySlot);
        return true;
    }

    // Exact identity only: instance void WindManagerTick() declared on
    // Verse.WindManager.
    private static MethodInfo StrictMethod()
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Instance | BindingFlags.Static;
        foreach (var method in typeof(WindManager).GetMethods(flags))
        {
            if (method.Name != nameof(WindManager.WindManagerTick)
                || method.DeclaringType != typeof(WindManager)
                || method.IsStatic
                || method.IsGenericMethodDefinition
                || method.ReturnType != typeof(void)
                || method.GetParameters().Length != 0)
            {
                continue;
            }

            return method;
        }

        return null;
    }
}
